using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Runtime;

public sealed class SystemdNotify : IDisposable
{
    public const string ThreadName = "systemd notify";
    public static readonly TimeSpan ReadyPoll = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan ReadyBlindLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

    /// <summary>The keep-alive goes out every <c>WATCHDOG_USEC</c> / this: one withheld beat is not yet a restart.</summary>
    public const int KeepAliveShare = 6;

    /// <summary>The longest beat a wait takes (<see cref="ManualResetEventSlim.Wait(TimeSpan)"/> refuses more).</summary>
    public static readonly TimeSpan LongestBeat = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>The shortest beat: a wait under a millisecond is no wait, and the thread would spin.</summary>
    public static readonly TimeSpan ShortestBeat = TimeSpan.FromMilliseconds(1);

    private static readonly object Gate = new();
    private static SystemdNotify? _installed;
    private static int _handlersAttached;
    private static System.Runtime.InteropServices.PosixSignalRegistration? _sigterm;
    private static int _threadsStarted;

    private readonly INotifyTransport _transport;
    private readonly IReadOnlyList<ServePort> _ports;
    private readonly Func<IReadOnlyCollection<int>> _listening;
    private readonly PoolPing _pool;
    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private readonly Func<long> _clock;
    private readonly TimeSpan _readyPoll;
    private readonly TimeSpan _readyBlindLimit;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly WarnBudget _listBudget;
    private readonly WarnBudget _sendBudget;
    private readonly WarnBudget _loopBudget;
    private int _started;
    private int _stopping;
    private int _disposed;
    private long _readySent;
    private long _keepAlives;
    private long _withheld;
    private long _stoppingSent;
    private long _listFailures;
    private long _sendFailures;
    private long _lastSentAt;
    private readonly bool _checks;
    private readonly LineGuard _lines = new();

    internal SystemdNotify(INotifyTransport transport, IReadOnlyList<ServePort> ports, Func<IReadOnlyCollection<int>> listening,
        TimeSpan? keepAlive, Action<string> info, Action<string> warn, Action<IThreadPoolWorkItem>? queue = null,
        Func<long>? clock = null, TimeSpan? readyPoll = null, TimeSpan? readyBlindLimit = null, TimeSpan? warnEvery = null,
        bool checks = true)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(listening);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(warn);
        if (ports.Count == 0)
            throw new ArgumentException("At least one port is needed.", nameof(ports));
        if (keepAlive is { } interval && interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(keepAlive));
        _transport = transport;
        _ports = ports;
        _listening = listening;
        KeepAlive = keepAlive is { } beat ? Beat(beat) : null;
        _checks = checks;
        _info = LineGuard.Of(info, _lines);
        _warn = LineGuard.Of(warn, _lines);
        _clock = clock ?? Stopwatch.GetTimestamp;
        _pool = new PoolPing(queue ?? (item => ThreadPool.UnsafeQueueUserWorkItem(item, preferLocal: false)), _clock);
        _readyPoll = readyPoll ?? ReadyPoll;
        _readyBlindLimit = readyBlindLimit ?? ReadyBlindLimit;
        var every = warnEvery ?? WarnEvery;
        _listBudget = new WarnBudget(every, _clock);
        _sendBudget = new WarnBudget(every, _clock);
        _loopBudget = new WarnBudget(every, _clock);
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
    }

    /// <summary>The rule the server runs with (testing.systemdWatchdog).</summary>
    public static SystemdWatchdogTestingRule Rule { get; private set; } = SystemdWatchdogTestingRule.Off;

    /// <summary>The running sender under <see cref="SystemdWatchdogTestingRule.Notify"/> with a notify socket; null otherwise.</summary>
    internal static SystemdNotify? Installed
    {
        get
        {
            lock (Gate)
                return _installed;
        }
    }

    /// <summary>The span between two keep-alives; null: READY=1 and STOPPING=1 only.</summary>
    public TimeSpan? KeepAlive { get; }

    /// <summary>False: every beat sends WATCHDOG=1 whatever the ports and the pool (Off under a Type=notify unit).</summary>
    internal bool Checks => _checks;

    internal bool ThreadAlive => _thread.IsAlive;
    internal long ReadySent => Interlocked.Read(ref _readySent);
    internal long KeepAlives => Interlocked.Read(ref _keepAlives);
    internal long Withheld => Interlocked.Read(ref _withheld);
    internal long StoppingSent => Interlocked.Read(ref _stoppingSent);
    internal long ListFailures => Interlocked.Read(ref _listFailures);
    internal long SendFailures => Interlocked.Read(ref _sendFailures);
    internal long LinesLost => _lines.Lost;

    /// <summary>Sets the rule.</summary>
    public static void Use(SystemdWatchdogTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.systemdWatchdog must be off or notify; the configuration gives {rule:D}.");
        var socket = Environment.GetEnvironmentVariable("NOTIFY_SOCKET");
        var watchdogUsec = string.IsNullOrEmpty(socket) ? null : Environment.GetEnvironmentVariable("WATCHDOG_USEC");
        var watchdogPid = string.IsNullOrEmpty(socket) ? null : Environment.GetEnvironmentVariable("WATCHDOG_PID");
        Use(rule, socket, watchdogUsec, watchdogPid, () => ServeCommandLine.Ports(Environment.GetCommandLineArgs()),
            address => new UnixNotifyTransport(address), ListeningPorts, ConsoleLog.Info, ConsoleLog.Warning, attachHandlers: true);
    }

    /// <summary><see cref="Use(SystemdWatchdogTestingRule)"/> on the given environment; returns the sender it started, or null.</summary>
    internal static SystemdNotify? Use(SystemdWatchdogTestingRule rule, string? socket, string? watchdogUsec, string? watchdogPid,
        Func<IReadOnlyList<ServePort>?> ports, Func<string, INotifyTransport> open, Func<IReadOnlyCollection<int>> listening,
        Action<string> info, Action<string> warn, bool attachHandlers, Action<IThreadPoolWorkItem>? queue = null,
        TimeSpan? readyPoll = null)
    {
        Rule = rule;
        Replace(null);
        if (string.IsNullOrEmpty(socket))
        {
            if (rule == SystemdWatchdogTestingRule.Notify)
                info("systemd watchdog: notify, but no NOTIFY_SOCKET (not a Type=notify unit): nothing is sent.");
            return null;
        }
        var checks = rule == SystemdWatchdogTestingRule.Notify;
        if (!checks)
            warn("systemd: NOTIFY_SOCKET is set (a Type=notify unit) but testing.systemdWatchdog " +
                "is off: READY=1 once the ports listen and WATCHDOG=1 on every beat without the port and thread-pool checks, so the " +
                "unit neither ends the start nor restarts the server; take WatchdogSec out of the unit.");
        if (AddressOf(socket) is not { } address)
        {
            warn($"systemd watchdog: NOTIFY_SOCKET \"{socket}\" is neither a path nor an abstract name: nothing is sent.");
            return null;
        }
        if (ports() is not { } served)
        {
            warn("systemd watchdog: this process's command line names no serve configuration: nothing is sent.");
            return null;
        }
        INotifyTransport transport;
        try
        {
            transport = open(address);
        }
        catch (Exception exception) when (exception is SocketException or PlatformNotSupportedException or ArgumentException)
        {
            warn($"systemd watchdog: no datagram socket for NOTIFY_SOCKET ({exception.GetType().Name}: {exception.Message}): nothing is sent.");
            return null;
        }
        var keepAlive = KeepAliveFrom(watchdogUsec, watchdogPid, Environment.ProcessId);
        var sender = new SystemdNotify(transport, served, listening, keepAlive, info, warn, queue, readyPoll: readyPoll, checks: checks);
        if (attachHandlers)
            AttachHandlers();
        Replace(sender);
        sender.Start();
        var watched = string.Join(", ", served.Where(port => port.Watched).Select(port => port.Port));
        info($"systemd watchdog: READY=1 when ports {string.Join(", ", served.Select(port => port.Port))} listen; " +
            (sender.KeepAlive is not { } every
                ? "no WATCHDOG_USEC, so no keep-alive."
                : checks
                    ? $"WATCHDOG=1 every {every.TotalSeconds:0.#} s while ports {watched} listen and the thread pool runs an item within that span."
                    : $"WATCHDOG=1 every {every.TotalSeconds:0.#} s, without checks."));
        return sender;
    }

    /// <summary>Sends STOPPING=1 once; from then on a closed port no longer withholds a keep-alive.</summary>
    public void Stopping(string cause)
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0 || Volatile.Read(ref _disposed) != 0)
            return;
        if (Send("STOPPING=1\nSTATUS=Stopping (" + cause + ")"))
            Interlocked.Increment(ref _stoppingSent);
    }

    internal void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        Interlocked.Increment(ref _threadsStarted);
        _thread.Start();
    }

    /// <summary>The address of <c>NOTIFY_SOCKET</c>: an absolute path as it is, <c>@name</c> as the abstract name <c>\0name</c>.</summary>
    internal static string? AddressOf(string? notifySocket)
    {
        if (string.IsNullOrEmpty(notifySocket))
            return null;
        if (notifySocket[0] == '@')
            return notifySocket.Length > 1 ? "\0" + notifySocket[1..] : null;
        return notifySocket[0] == '/' ? notifySocket : null;
    }

    internal static TimeSpan? KeepAliveFrom(string? watchdogUsec, string? watchdogPid, int processId)
    {
        if (!ulong.TryParse(watchdogUsec, NumberStyles.None, CultureInfo.InvariantCulture, out var microseconds) ||
            microseconds is 0 or > long.MaxValue / 10)
            return null;
        if (!string.IsNullOrEmpty(watchdogPid) &&
            (!int.TryParse(watchdogPid, NumberStyles.None, CultureInfo.InvariantCulture, out var owner) || owner != processId))
            return null;
        return Beat(TimeSpan.FromTicks((long)microseconds * TimeSpan.TicksPerMicrosecond / KeepAliveShare));
    }

    private static TimeSpan Beat(TimeSpan beat) => beat > LongestBeat ? LongestBeat : beat < ShortestBeat ? ShortestBeat : beat;

    /// <summary>The local TCP ports in the LISTEN state in this network namespace (on Linux /proc/net/tcp and tcp6).</summary>
    internal static IReadOnlyCollection<int> ListeningPorts()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The listening ports are read on Linux and Windows only.");
        var ports = new HashSet<int>();
        foreach (var endpoint in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            ports.Add(endpoint.Port);
        return ports;
    }

    private static void Replace(SystemdNotify? sender)
    {
        SystemdNotify? previous;
        lock (Gate)
        {
            previous = _installed;
            _installed = sender;
        }
        previous?.Dispose();
    }

    internal static void AttachHandlers()
    {
        if (Interlocked.Exchange(ref _handlersAttached, 1) != 0)
            return;
        Console.CancelKeyPress += (_, _) => Installed?.Stopping("SIGINT");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Installed?.Stopping("process exit");
        // SIGTERM (kill, or a unit without KillSignal=SIGINT) ends the process with 143 and no ProcessExit; the handler only sends
        // STOPPING=1 and leaves the signal's own action as it is.
        if (OperatingSystem.IsLinux())
            _sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => Installed?.Stopping("SIGTERM"));
    }

    private void Run()
    {
        if (!AwaitReady() || KeepAlive is not { } interval)
            return;
        var inRow = 0;
        while (!_quit.Wait(interval))
        {
            try
            {
                var cause = _checks ? Check() : null;
                if (cause is null)
                {
                    if (Send("WATCHDOG=1"))
                        Interlocked.Increment(ref _keepAlives);
                    if (inRow > 0)
                        _info($"systemd watchdog: keep-alive sent again after {inRow} withheld.");
                    inRow = 0;
                    continue;
                }
                inRow++;
                Interlocked.Increment(ref _withheld);
                var quiet = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastSentAt), _clock());
                _warn($"systemd watchdog: keep-alive withheld ({cause}; {inRow} in a row, the last one went out " +
                    $"{quiet.TotalSeconds:0.#} s ago); systemd restarts the server once WatchdogSec passes without one.");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The keep-alive goes out: a fault of this check proves nothing about the server.
                if (Send("WATCHDOG=1"))
                    Interlocked.Increment(ref _keepAlives);
                if (_loopBudget.Take(out var more))
                    _warn($"systemd watchdog: the check failed ({exception.GetType().Name}: {exception.Message}); keep-alive sent" +
                        (more > 0 ? $" ({more} more since the last line)." : "."));
            }
        }
    }

    private bool AwaitReady()
    {
        long? blindSince = null;
        while (Volatile.Read(ref _stopping) == 0)
        {
            try
            {
                var listening = _listening();
                blindSince = null;
                if (_ports.All(port => listening.Contains(port.Port)))
                    return SendReady("READY=1\nSTATUS=Listening on " + string.Join(", ", _ports.Select(port => $"{port.Name} {port.Port}")));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                ListFailed(exception);
                blindSince ??= _clock();
                if (Stopwatch.GetElapsedTime(blindSince.Value, _clock()) >= _readyBlindLimit)
                    return SendReady("READY=1\nSTATUS=Ports not readable; started");
            }
            if (_quit.Wait(_readyPoll))
                return false;
        }
        return false;
    }

    private bool SendReady(string state)
    {
        if (Send(state))
            Interlocked.Increment(ref _readySent);
        return true;
    }

    /// <summary>Null while the process serves; otherwise why the keep-alive is withheld.</summary>
    private string? Check()
    {
        var causes = new List<string>(2);
        if (Volatile.Read(ref _stopping) == 0)
        {
            try
            {
                var listening = _listening();
                foreach (var port in _ports)
                    if (port.Watched && !listening.Contains(port.Port))
                        causes.Add($"{port.Name} port {port.Port} is not listening");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                ListFailed(exception);
            }
        }
        if (_pool.Stalled(out var waited))
            causes.Add($"no thread-pool item ran for {waited.TotalSeconds:0.#} s");
        return causes.Count == 0 ? null : string.Join("; ", causes);
    }

    private void ListFailed(Exception exception)
    {
        Interlocked.Increment(ref _listFailures);
        if (_listBudget.Take(out var more))
            _warn($"systemd watchdog: the listening ports could not be read ({exception.GetType().Name}: {exception.Message})" +
                (more > 0 ? $"; {more} more since the last line." : "."));
    }

    private bool Send(string state)
    {
        try
        {
            _transport.Send(state);
            Volatile.Write(ref _lastSentAt, _clock());
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _sendFailures);
            if (_sendBudget.Take(out var more))
                _warn($"systemd watchdog: {state.Split('\n')[0]} not sent ({exception.GetType().Name}: {exception.Message})" +
                    (more > 0 ? $"; {more} more since the last line." : "."));
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (Volatile.Read(ref _started) != 0 && _thread != Thread.CurrentThread)
            _thread.Join();
        _transport.Dispose();
        _quit.Dispose();
    }

    /// <summary>
    /// One thread-pool item in flight at a time: <see cref="Stalled"/> is true while the item queued by its previous call has not started;
    /// otherwise it queues a new one.
    /// </summary>
    private sealed class PoolPing(Action<IThreadPoolWorkItem> queue, Func<long> clock) : IThreadPoolWorkItem
    {
        private long _queuedAt;
        private int _inFlight;

        public bool Stalled(out TimeSpan waited)
        {
            if (Volatile.Read(ref _inFlight) != 0)
            {
                waited = Stopwatch.GetElapsedTime(Volatile.Read(ref _queuedAt), clock());
                return true;
            }
            waited = TimeSpan.Zero;
            Volatile.Write(ref _queuedAt, clock());
            Volatile.Write(ref _inFlight, 1);
            queue(this);
            return false;
        }

        public void Execute() => Volatile.Write(ref _inFlight, 0);
    }
}

/// <summary>A port of the <c>serve</c> configuration.</summary>
internal readonly record struct ServePort(string Name, int Port, bool Watched = true);

internal static class ServeCommandLine
{
    public static IReadOnlyList<ServePort>? Ports(string[] commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var at = Array.FindIndex(commandLine, 0, Math.Min(commandLine.Length, 2),
            item => string.Equals(item, "serve", StringComparison.OrdinalIgnoreCase));
        if (at < 0)
            return null;
        try
        {
            return From(ServerOptions.Load(commandLine[(at + 1)..]));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or
                                              ArgumentException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The four ports of <paramref name="options"/>.</summary>
    public static IReadOnlyList<ServePort> From(ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            new ServePort("Launcher", options.Launcher.Port, Watched: false), new ServePort("Login", options.Login.Port),
            new ServePort("Game", options.Game.Port), new ServePort("Battle", options.Battle.Port),
        ];
    }
}

/// <summary>The datagram socket sd_notify writes to.</summary>
internal interface INotifyTransport : IDisposable
{
    /// <summary>Sends one state datagram ("READY=1", "WATCHDOG=1"...); throws when it is not sent whole.</summary>
    void Send(string state);
}

/// <summary>An unconnected Unix datagram socket to the address of <c>NOTIFY_SOCKET</c>.</summary>
internal sealed class UnixNotifyTransport : INotifyTransport
{
    private readonly Socket _socket;
    private readonly UnixDomainSocketEndPoint _endpoint;

    public UnixNotifyTransport(string address)
    {
        _endpoint = new UnixDomainSocketEndPoint(address);
        _socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
    }

    public void Send(string state)
    {
        var bytes = Encoding.UTF8.GetBytes(state);
        var sent = _socket.SendTo(bytes, SocketFlags.None, _endpoint);
        if (sent != bytes.Length)
            throw new IOException($"{sent} of {bytes.Length} bytes sent.");
    }

    public void Dispose() => _socket.Dispose();
}

/// <summary>A line writer for a dedicated thread.</summary>
internal sealed class LineGuard
{
    private long _lost;

    public long Lost => Interlocked.Read(ref _lost);

    public static Action<string> Of(Action<string> write, LineGuard guard)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(guard);
        return line =>
        {
            try
            {
                write(line);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Interlocked.Increment(ref guard._lost);
            }
        };
    }
}

/// <summary>
/// One line at most every span for a kind of failure; <see cref="Take"/> says whether this one is written and how many were left out since
/// the previous written one.
/// </summary>
internal sealed class WarnBudget(TimeSpan every, Func<long> clock)
{
    private readonly object _gate = new();
    private long _lastAt;
    private bool _any;
    private long _skipped;

    public bool Take(out long skipped)
    {
        var now = clock();
        lock (_gate)
        {
            if (_any && Stopwatch.GetElapsedTime(_lastAt, now) < every)
            {
                _skipped++;
                skipped = 0;
                return false;
            }
            _any = true;
            _lastAt = now;
            skipped = _skipped;
            _skipped = 0;
            return true;
        }
    }
}
