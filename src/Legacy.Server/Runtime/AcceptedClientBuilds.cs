using System.Security.Cryptography;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Runtime;

/// <summary>
/// The client builds the lessons of the first battle run with. A build is told by its size and hash, not by its file name, and the
/// login host written into it does not count.
/// </summary>
public static class AcceptedClientBuilds
{
    /// <summary>One accepted build: the hash of its hash, the same with the login host's bytes set to zero, and what it is.</summary>
    public sealed record Build(string Hash, string HostlessHash, string What);

    /// <summary>The accepted builds.</summary>
    public static IReadOnlyList<Build> Table { get; } =
    [
        new("2A2D558156AF2401B01107CBCF82031CA74F17446F707F036BCCCAB36ED05F37",
            "3872CAF4887F5D4656E591C71B46B59655DB1F4894414E9F7F5F858EB7F040E3", "the client"),
        new("6C18FE188C25A35F916C84296EF1C3E96C5DCA8095FD75BBD3B5558E74B8E582",
            "F7BA64C9EDCEED2EA4357B1D98BC3B938C80E0294D67543302838F52AF739DE1", "the updated client"),
    ];

    private const long Size = 7_499_776;
    private const int HostOffset = 0x64D04C, HostLength = 40, ChunkBytes = 81_920;

    /// <summary>The unpacked executable of a client folder, or null when it holds none.</summary>
    public static string? Executable(string clientRoot) =>
        Directory.EnumerateFiles(clientRoot, "*Game.exe").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    /// <summary>The accepted build in the configured client folder, or null; a folder with an unpacked executable is checked by that one.</summary>
    public static Build? Find(ServerOptions options)
    {
        if (options.Testing.Progression != ProgressionTestingRule.Retail || !options.EnableTutorialFlowPreview ||
            Executable(options.ClientRoot) is not null)
            return null;
        foreach (var path in Directory.EnumerateFiles(options.ClientRoot, "*.bin").Order(StringComparer.OrdinalIgnoreCase))
            if (new FileInfo(path).Length == Size && Match(path) is { } build)
                return build;
        return null;
    }

    /// <summary>The lessons' profile of an accepted build in the client folder, or null.</summary>
    public static string? TutorialProfile(ServerOptions options)
    {
        if (Find(options) is not { } build)
            return null;
        ConsoleLog.Info($"Client build: {build.Hash[..8]} accepted ({build.What}).");
        return BronzeSpearLessonRecognizer.VerifiedClientSha256;
    }

    /// <summary>One read of the file through a fixed buffer: its hash as it is and with the login host set to zero.</summary>
    private static Build? Match(string path)
    {
        using var stream = File.OpenRead(path);
        using var exact = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var hostless = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[ChunkBytes];
        var host = new byte[HostLength];
        long position = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (position + read > Size)
                return null;
            exact.AppendData(buffer, 0, read);
            var from = Math.Max(HostOffset, position);
            var to = Math.Min(HostOffset + HostLength, position + read);
            if (from < to)
            {
                var part = buffer.AsSpan((int)(from - position), (int)(to - from));
                part.CopyTo(host.AsSpan((int)(from - HostOffset)));
                part.Clear();
            }
            hostless.AppendData(buffer, 0, read);
            position += read;
        }
        var sha = Convert.ToHexString(SHA256.HashData(exact.GetHashAndReset()));
        var shaWithoutHost = Convert.ToHexString(SHA256.HashData(hostless.GetHashAndReset()));
        return Table.FirstOrDefault(build => build.Hash == sha) ??
               (HoldsHost(host) ? Table.FirstOrDefault(build => build.HostlessHash == shaWithoutHost) : null);
    }

    /// <summary>Whether the bytes hold a host name: printable characters, then only zeros.</summary>
    private static bool HoldsHost(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.IndexOf((byte)0);
        if (length <= 0 || bytes[length..].ContainsAnyExcept((byte)0))
            return false;
        return !bytes[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E);
    }
}
