using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

public static class AcceptErrors
{
    /// <summary>The first wait after a failed accept.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromMilliseconds(10);

    /// <summary>The first wait when the system is out of sockets or buffers (EMFILE/ENFILE, ENOBUFS).</summary>
    public static readonly TimeSpan ResourceWait = TimeSpan.FromMilliseconds(100);

    /// <summary>The wait doubles after every failure in a row up to this.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1);

    /// <summary>At most one WARN line per port in this period; the others are counted on the next line.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    private static volatile AcceptErrorsTestingRule _rule = AcceptErrorsTestingRule.Stop;
    private static long _failures;
    private static long _ends;

    public static AcceptErrorsTestingRule Rule => _rule;

    public static bool Active => _rule == AcceptErrorsTestingRule.Continue;

    /// <summary>Failed accepts accepted again, every port together.</summary>
    public static long Failures => Interlocked.Read(ref _failures);

    internal static Func<TcpListener, CancellationToken, ValueTask<TcpClient>>? AcceptHook { get; set; }

    /// <summary>The rule of every accept loop started afterwards; a number outside the enum is refused.</summary>
    public static void Use(AcceptErrorsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.acceptErrors has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    public static async Task RunAsync(TcpListener listener, string name, Action<TcpClient> accepted,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ArgumentNullException.ThrowIfNull(accepted);
        var lines = new LineGate(LinePeriod);
        var inARow = 0;
        var wait = TimeSpan.Zero;
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await (AcceptHook is { } seam
                    ? seam(listener, cancellationToken)
                    : listener.AcceptTcpClientAsync(cancellationToken));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsTransient(exception))
            {
                inARow++;
                wait = NextWait(wait, exception);
                Interlocked.Increment(ref _failures);
                if (lines.TryPass(out var hidden))
                    LastChance.GuardedLine(error: false, $"{name} accept failed: {Describe(exception)} ({inARow} in a row); accepting again in " +
                        $"{wait.TotalMilliseconds:0} ms" + (hidden > 0 ? $" ({hidden} more not shown)" : "") + ".");
                await Task.Delay(wait, cancellationToken);
                continue;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref _ends);
                LastChance.GuardedLine(error: true, $"{name} stopped accepting: {Describe(exception)}; the port accepts no new connection " +
                    "until the server starts again.");
                throw;
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested && IsTransient(exception))
            {
                // A failed accept that completed while the server was stopping is the stop: TcpService ends on the
                // OperationCanceledException it already catches, not on the accept's own exception.
                throw new OperationCanceledException("The server stopped while an accept failed.", exception, cancellationToken);
            }
            inARow = 0;
            wait = TimeSpan.Zero;
            // testing.battlePortAdmission: an address with no live lease on the Battle process's public port is closed here, before the
            // connection's key exchange and hello.
            if (BattlePortAdmission.Closes(listener, client))
                continue;
            if (ConnectionRateLimiter.Closes(listener, client))
                continue;
            accepted(client);
        }
    }

    /// <summary>A failure after which the listener can accept again.</summary>
    internal static bool IsTransient(Exception exception) => exception switch
    {
        SocketException socket => socket.SocketErrorCode is not (SocketError.OperationAborted or SocketError.Interrupted
            or SocketError.NotSocket or SocketError.InvalidArgument or SocketError.Shutdown),
        ObjectDisposedException => false,
        IOException => true,
        _ => false,
    };

    /// <summary>10 ms (100 ms out of sockets or buffers) after an accept, then double the last wait, at most 1 s.</summary>
    internal static TimeSpan NextWait(TimeSpan last, Exception exception)
    {
        var next = last <= TimeSpan.Zero ? FirstWait : last * 2;
        if (exception is SocketException { SocketErrorCode: SocketError.TooManyOpenSockets or SocketError.NoBufferSpaceAvailable }
            && next < ResourceWait)
            next = ResourceWait;
        return next > LongestWait ? LongestWait : next;
    }

    private static string Describe(Exception exception) => exception is SocketException socket
        ? $"{socket.SocketErrorCode} ({socket.ErrorCode})"
        : $"{exception.GetType().Name}: {exception.Message}";
}
