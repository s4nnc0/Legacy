using System.Net;
using System.Net.Sockets;
using System.Text;
using Legacy.Server.Transport;

namespace Legacy.Server.Services;

public sealed class LauncherManifestService : TcpService
{
    public const string ManifestPath = "/launcher/no-update.bin";
    internal static readonly byte[] Manifest =
        Convert.FromHexString("00FFFFFF53420F00FFFFFF49420F0000000000");
    private const int MaximumHeaderLength = 8192;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    public LauncherManifestService(IPEndPoint endpoint) : base("Launcher", endpoint)
    {
    }

    protected override async Task HandleClientAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        var stream = client.GetStream();
        var request = new byte[MaximumHeaderLength];
        var length = 0;

        while (length < request.Length)
        {
            var read = await stream.ReadAsync(request.AsMemory(length), timeout.Token);
            if (read == 0)
                return;
            length += read;
            if (request.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
                continue;
            var response = SelectResponse(request.AsSpan(0, length));
            await stream.WriteAsync(response, timeout.Token);
            return;
        }

        await stream.WriteAsync(BuildResponse(431, "Request Header Fields Too Large", []), timeout.Token);
    }

    internal static byte[] SelectResponse(ReadOnlySpan<byte> request)
    {
        var headerEnd = request.IndexOf("\r\n\r\n"u8);
        if (headerEnd < 0)
            return BuildResponse(400, "Bad Request", []);
        var lineEnd = request[..headerEnd].IndexOf("\r\n"u8);
        if (lineEnd <= 0)
            return BuildResponse(400, "Bad Request", []);
        var fields = Encoding.ASCII.GetString(request[..lineEnd]).Split(' ');
        if (fields.Length != 3 || fields[2] is not ("HTTP/1.0" or "HTTP/1.1"))
            return BuildResponse(400, "Bad Request", []);
        if (!string.Equals(fields[0], "GET", StringComparison.Ordinal))
            return BuildResponse(405, "Method Not Allowed", []);
        return string.Equals(fields[1], ManifestPath, StringComparison.Ordinal)
            ? BuildResponse(200, "OK", Manifest)
            : BuildResponse(404, "Not Found", []);
    }

    internal static byte[] BuildResponse(int code, string reason, ReadOnlySpan<byte> body)
    {
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {reason}\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n");
        var response = new byte[header.Length + body.Length];
        header.CopyTo(response, 0);
        body.CopyTo(response.AsSpan(header.Length));
        return response;
    }
}
