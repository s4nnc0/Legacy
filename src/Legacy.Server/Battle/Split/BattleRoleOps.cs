using System.Runtime.InteropServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Runtime;

namespace Legacy.Server.Battle.Split;

public static class BattleRoleOps
{
    private static readonly object Gate = new();
    private static SystemdNotify? _notify;
    private static StatusFile? _status;
    private static PosixSignalRegistration? _sigterm;
    private static int _handlersAttached;
    private static string? _configPath;
    private static int _publicPort;
    private static int _linkPort;

    /// <summary>True in the Battle process only, from before its rules are set.</summary>
    public static bool Active { get; private set; }

    /// <summary>The Battle process's testing.systemdWatchdog.</summary>
    public static SystemdWatchdogTestingRule SystemdRule { get; private set; } = SystemdWatchdogTestingRule.Off;

    /// <summary>The Battle process's testing.statusFile.</summary>
    public static StatusFileTestingRule StatusRule { get; private set; } = StatusFileTestingRule.Off;

    /// <summary>The Battle process's testing.configCheck.</summary>
    public static ConfigCheckTestingRule ConfigCheckRule { get; private set; } = ConfigCheckTestingRule.Silent;

    internal static SystemdNotify? Notify
    {
        get
        {
            lock (Gate)
                return _notify;
        }
    }

    /// <summary>Makes the Battle process's operations the ones the rules set: its configuration file and its two ports.</summary>
    internal static void Activate(string? configPath, int publicPort, int linkPort)
    {
        _configPath = configPath;
        _publicPort = publicPort;
        _linkPort = linkPort;
        Active = true;
        // testing.battlePortAdmission filters this process's public port, never the town's.
        Transport.BattlePortAdmission.Guard(publicPort);
    }

    private static IBattleLinkServer? _link;
    private static string? _drainPath;

    /// <summary>After the link starts.</summary>
    internal static IDisposable Attach(IBattleLinkServer link, string drainPath, Action stop)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrWhiteSpace(drainPath);
        ArgumentNullException.ThrowIfNull(stop);
        Volatile.Write(ref _drainPath, drainPath);
        Volatile.Write(ref _link, link);
        BattleStopEvent? stopEvent = null;
        if (OperatingSystem.IsWindows())
        {
            var name = BattleStopEvent.EventName(_publicPort);
            try
            {
                stopEvent = BattleStopEvent.Start(name, stop);
                if (stopEvent.Shared)
                    ConsoleLog.Warning($"Battle process: the stop event {name} existed already (another Battle process on port {_publicPort}?); " +
                        "it was reset and is this process's now.");
                ConsoleLog.Info($"Battle process: stop event {name} (the process then " +
                    "stops as on Ctrl+C, its unconfirmed results to the spill).");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                ConsoleLog.Warning($"Battle process: no stop event {name} ({exception.GetType().Name}: {exception.Message}); a stop by the " +
                    "scripts ends this process by force.");
            }
        }
        return new Attachment(stopEvent);
    }

    /// <summary>What <see cref="Attach"/> started; its end forgets the link.</summary>
    private sealed class Attachment(BattleStopEvent? stopEvent) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            stopEvent?.Dispose();
            Volatile.Write(ref _link, null);
        }
    }

    /// <summary>The Battle process's keys of the status file after the town's (<see cref="IStatusExtra"/>).</summary>
    internal sealed class LinkStatus(Func<IBattleLinkServer?> link, Func<string?> drainPath) : IStatusExtra
    {
        public static readonly IReadOnlyList<string> Names =
            ["linkUp", "accepting", "draining", "outbox", "spill", "outboxHeld", "campaignBattles"];

        public IReadOnlyList<string> Keys => Names;

        public IReadOnlyList<string> RunningKeys { get; } = ["outboxHeld", "campaignBattles"];

        public long Value(string key)
        {
            var server = link();
            return key switch
            {
                "linkUp" => server is null ? -1 : server.Connected ? 1 : 0,
                "accepting" => server is LinkServer live ? live.Health().Accepting ? 1 : 0 : -1,
                "draining" => drainPath() is { } path ? File.Exists(path) ? 1 : 0 : -1,
                "outbox" => server?.OutboxDepth ?? -1,
                "spill" => server?.SpillDepth ?? -1,
                "outboxHeld" => server switch
                {
                    null => -1,
                    LinkServer live => HeldOf(live),
                    ILinkStatusCounts counts => counts.OutboxHeld,
                    _ => server.OutboxDepth,
                },
                "campaignBattles" => server switch
                {
                    null => -1,
                    LinkServer live => live.Health().ActiveSolos,
                    ILinkStatusCounts counts => counts.CampaignBattles,
                    _ => -1,
                },
                _ => throw new ArgumentOutOfRangeException(nameof(key)),
            };
        }

        /// <summary>The outbox's messages but the results given to the spill (written there, or about to be at the stop).</summary>
        internal static int HeldOf(LinkServer server) =>
            server.Outbox.Snapshot().Count(entry => !(entry.IsResult && entry.SpillQueued));
    }

    /// <summary>The counts of a link the status keys read that <see cref="IBattleLinkServer"/> does not carry.</summary>
    internal interface ILinkStatusCounts
    {
        int OutboxHeld { get; }

        int CampaignBattles { get; }
    }

    /// <summary>The ports READY=1 waits for, in the order the process opens them.</summary>
    internal static IReadOnlyList<ServePort> Ports(int publicPort, int linkPort) =>
        [new ServePort("Battle", publicPort), new ServePort("Link", linkPort)];

    /// <summary>Warn: the keys of the <c>serve-battle</c> configuration that name no setting, one line.</summary>
    public static void UseConfigCheck(ConfigCheckTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.configCheck must be silent or warn; the configuration gives {rule:D}.");
        ConfigCheckRule = rule;
        if (rule == ConfigCheckTestingRule.Silent)
            return;
        if (_configPath is not { } path)
        {
            ConsoleLog.Warning("Configuration check: the Battle process names no configuration file; nothing is checked.");
            return;
        }
        IReadOnlyList<string> unknown;
        int keys;
        try
        {
            unknown = ConfigKeyCheck.UnknownKeys(File.ReadAllText(path), out keys);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ConsoleLog.Warning($"Configuration check: {path} could not be read again ({exception.GetType().Name}: {exception.Message}).");
            return;
        }
        if (unknown.Count == 0)
            ConsoleLog.Info(ConfigKeyCheck.Describe(path, unknown, keys));
        else
            ConsoleLog.Warning(ConfigKeyCheck.Describe(path, unknown, keys));
    }

    public static void UseSystemd(SystemdWatchdogTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.systemdWatchdog must be off or notify; the configuration gives {rule:D}.");
        var socket = Environment.GetEnvironmentVariable("NOTIFY_SOCKET");
        RefuseOffUnderNotify(rule, socket);
        SystemdRule = rule;
        Replace(ref _notify, null);
        if (rule == SystemdWatchdogTestingRule.Off)
            return;
        if (string.IsNullOrEmpty(socket))
        {
            ConsoleLog.Info("systemd watchdog (Battle process): notify, but no NOTIFY_SOCKET (not a Type=notify unit): nothing is sent.");
            return;
        }
        if (SystemdNotify.AddressOf(socket) is not { } address)
        {
            ConsoleLog.Warning($"systemd watchdog (Battle process): NOTIFY_SOCKET \"{socket}\" is neither a path nor an abstract name: nothing is sent.");
            return;
        }
        INotifyTransport transport;
        try
        {
            transport = new UnixNotifyTransport(address);
        }
        catch (Exception exception) when (exception is System.Net.Sockets.SocketException or PlatformNotSupportedException or ArgumentException)
        {
            ConsoleLog.Warning($"systemd watchdog (Battle process): no datagram socket for NOTIFY_SOCKET ({exception.GetType().Name}: " +
                $"{exception.Message}): nothing is sent.");
            return;
        }
        var keepAlive = SystemdNotify.KeepAliveFrom(Environment.GetEnvironmentVariable("WATCHDOG_USEC"),
            Environment.GetEnvironmentVariable("WATCHDOG_PID"), Environment.ProcessId);
        var ports = Ports(_publicPort, _linkPort);
        var sender = CreateNotify(transport, ports, SystemdNotify.ListeningPorts, keepAlive);
        AttachHandlers();
        Replace(ref _notify, sender);
        sender.Start();
        ConsoleLog.Info($"systemd watchdog (Battle process): READY=1 when ports {string.Join(", ", ports.Select(port => port.Port))} listen; " +
            (keepAlive is { } every
                ? $"WATCHDOG=1 every {every.TotalSeconds:0.#} s while they listen and the thread pool runs an item within that span."
                : "no WATCHDOG_USEC, so no keep-alive."));
    }

    /// <summary>Throws when <paramref name="rule"/> is off while systemd waits for READY=1 (<c>NOTIFY_SOCKET</c> set).</summary>
    internal static void RefuseOffUnderNotify(SystemdWatchdogTestingRule rule, string? notifySocket)
    {
        if (rule == SystemdWatchdogTestingRule.Off && !string.IsNullOrEmpty(notifySocket))
            throw new InvalidDataException("testing.systemdWatchdog is off but NOTIFY_SOCKET is set (a Type=notify unit): the Battle " +
                "process would never send READY=1; set \"systemdWatchdog\": \"notify\" or take WatchdogSec out of the unit.");
    }

    /// <summary>The sender for the Battle process's ports, its transport, pool, clock and lines given.</summary>
    internal static SystemdNotify CreateNotify(INotifyTransport transport, IReadOnlyList<ServePort> ports,
        Func<IReadOnlyCollection<int>> listening, TimeSpan? keepAlive, Action<IThreadPoolWorkItem>? queue = null,
        Func<long>? clock = null, TimeSpan? readyPoll = null, Action<string>? info = null, Action<string>? warn = null) =>
        new(transport, ports, listening, keepAlive, info ?? ConsoleLog.Info, warn ?? ConsoleLog.Warning, queue, clock, readyPoll);

    /// <summary>
    /// Write: <c>status.json</c> every 10 s, counting the public Battle port as <c>battleConnections</c> (the other ports are -1).
    /// </summary>
    public static void UseStatusFile(StatusFileTestingRule rule, string? configuredPath)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.statusFile must be off or write; the configuration gives {rule:D}.");
        StatusRule = rule;
        Replace(ref _status, null);
        if (rule == StatusFileTestingRule.Off)
            return;
        var path = StatusPathFor(configuredPath, Environment.GetEnvironmentVariable("STATE_DIRECTORY"));
        var sources = new RegistrySources([new ServePort("Battle", _publicPort)], StatusFile.ConnectionsByPort, ConsoleLog.Warning);
        var writer = new StatusFile(path, StatusFile.DefaultInterval, sources, () => DateTimeOffset.UtcNow, ConsoleLog.Warning,
            extra: new LinkStatus(() => Volatile.Read(ref _link), () => Volatile.Read(ref _drainPath)));
        Replace(ref _status, writer);
        writer.Start();
        ConsoleLog.Info($"Status file (Battle process): {writer.Path} every {StatusFile.DefaultInterval.TotalSeconds:0} s; battleConnections " +
            $"counts port {_publicPort}, the town's ports are -1; linkUp, accepting, draining, outbox, spill, outboxHeld and campaignBattles " +
            "follow (outboxHeld or campaignBattles above 0 is a battle running).");
    }

    /// <summary>The Battle process's status file.</summary>
    internal static string StatusPathFor(string? configuredPath, string? stateDirectory)
    {
        if (!OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(stateDirectory))
            return Path.Combine(Path.GetFullPath(stateDirectory.Split(':')[0]), StatusFile.FileName);
        var town = StatusFile.PathFor(configuredPath);
        return Path.Combine(Path.GetDirectoryName(town) ?? ".", "battle", StatusFile.FileName);
    }

    /// <summary>STOPPING=1 once (the stop of the Battle process).</summary>
    internal static void Stopping(string cause)
    {
        try
        {
            Notify?.Stopping(cause);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[WARN] systemd watchdog (Battle process): STOPPING=1 failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Ends the sender and the status writer (the process's stop).</summary>
    internal static void Stop()
    {
        Replace(ref _notify, null);
        Replace(ref _status, null);
    }

    private static void AttachHandlers()
    {
        if (Interlocked.Exchange(ref _handlersAttached, 1) != 0)
            return;
        Console.CancelKeyPress += (_, _) => Stopping("SIGINT");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stopping("process exit");
        if (OperatingSystem.IsLinux())
            _sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => Stopping("SIGTERM"));
    }

    private static void Replace<T>(ref T? slot, T? value) where T : class, IDisposable
    {
        T? previous;
        lock (Gate)
        {
            previous = slot;
            slot = value;
        }
        previous?.Dispose();
    }
}
