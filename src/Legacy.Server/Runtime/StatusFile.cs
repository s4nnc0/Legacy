using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Runtime;

public sealed class StatusFile : IDisposable
{
    public const string ThreadName = "status file";
    public const string FileName = "status.json";
    public const int Schema = 1;
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(30);

    /// <summary>The keys of the file, in their order.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "schema", "unixTime", "pid", "uptimeSeconds", "intervalSeconds", "battleRunning",
        "arenaBattles", "arenaFinishing", "arenaStuck", "arenaSeats", "arenaOldestSeconds", "arenaConnections",
        "battleConnections", "soloBattleConnections", "resultsPending", "gameConnections", "loginConnections",
        "launcherPort", "loginPort", "gamePort", "battlePort",
    ];

    private static readonly object Gate = new();
    private static StatusFile? _installed;
    private static int _threadsStarted;

    private readonly IStatusSources _sources;
    private readonly IStatusExtra? _extra;
    private readonly IReadOnlyList<string> _keys;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string> _warn;
    private readonly TimeSpan _interval;
    private readonly DateTimeOffset _startedAt;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly WarnBudget _budget;
    private int _started;
    private int _disposed;
    private long _written;
    private long _failures;
    private readonly LineGuard _lines = new();

    internal StatusFile(string path, TimeSpan interval, IStatusSources sources, Func<DateTimeOffset> clock, Action<string> warn,
        TimeSpan? warnEvery = null, IStatusExtra? extra = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(warn);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));
        if (extra is not null && extra.Keys.Any(key => Keys.Contains(key)))
            throw new ArgumentException("An extra key of the status file is one of its own keys.", nameof(extra));
        Path = System.IO.Path.GetFullPath(path);
        _interval = interval;
        _sources = sources;
        _extra = extra;
        _keys = extra is null ? Keys : [.. Keys, .. extra.Keys];
        _clock = clock;
        _warn = LineGuard.Of(warn, _lines);
        _startedAt = clock();
        _budget = new WarnBudget(warnEvery ?? SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
    }

    /// <summary>The rule the server runs with (testing.statusFile).</summary>
    public static StatusFileTestingRule Rule { get; private set; } = StatusFileTestingRule.Off;

    /// <summary>The running writer under <see cref="StatusFileTestingRule.Write"/>; null under Off.</summary>
    internal static StatusFile? Installed
    {
        get
        {
            lock (Gate)
                return _installed;
        }
    }

    /// <summary>The file's full path.</summary>
    public string Path { get; }

    internal bool ThreadAlive => _thread.IsAlive;
    internal long Written => Interlocked.Read(ref _written);
    internal long Failures => Interlocked.Read(ref _failures);
    internal long LinesLost => _lines.Lost;

    /// <summary>Sets the rule.</summary>
    public static void Use(StatusFileTestingRule rule, string? configuredPath)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.statusFile must be off or write; the configuration gives {rule:D}.");
        Rule = rule;
        Replace(null);
        if (rule == StatusFileTestingRule.Off)
            return;
        var ports = ServeCommandLine.Ports(Environment.GetCommandLineArgs());
        var sources = new RegistrySources(ports, ConnectionsByPort, ConsoleLog.Warning);
        var writer = new StatusFile(PathFor(configuredPath), DefaultInterval, sources, () => DateTimeOffset.UtcNow, ConsoleLog.Warning);
        Replace(writer);
        writer.Start();
        ConsoleLog.Info($"Status file: {writer.Path} every {DefaultInterval.TotalSeconds:0} s" +
            (ports is null ? " (no serve configuration on the command line: the connection counts are -1)" : "") + ".");
        if (RegistrySources.Missing is { Length: > 0 } missing)
            ConsoleLog.Warning($"Status file: {missing} not found; those counts are written as -1, which reads as a battle running.");
    }

    /// <summary>The file for <c>testing.statusFilePath</c>: the configured path.</summary>
    public static string PathFor(string? configured) =>
        PathFor(configured, OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("STATE_DIRECTORY"));

    /// <summary>
    /// <see cref="PathFor(string?)"/> for a <c>STATE_DIRECTORY</c> value (systemd joins several directories with ':'; the first is this
    /// unit's own).
    /// </summary>
    internal static string PathFor(string? configured, string? stateDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return System.IO.Path.GetFullPath(configured);
        if (stateDirectory?.Split(':')[0] is { Length: > 0 } state)
            return System.IO.Path.Combine(System.IO.Path.GetFullPath(state), FileName);
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Legacy", FileName);
    }

    internal void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        Interlocked.Increment(ref _threadsStarted);
        _thread.Start();
    }

    /// <summary>Builds and writes one file now (the thread does this every interval).</summary>
    internal bool WriteOnce()
    {
        string text;
        try
        {
            text = Format(Snapshot(), _keys);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Failed("could not be built", exception);
            return false;
        }
        try
        {
            WriteWhole(Path, text);
            Interlocked.Increment(ref _written);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("could not be written", exception);
            return false;
        }
    }

    /// <summary>The values of one file, by key.</summary>
    internal IReadOnlyDictionary<string, long> Snapshot()
    {
        var now = _clock();
        var arena = _sources.Arena(now);
        var connections = _sources.Connections();
        long Port(string name) => _sources.PortOf(name) ?? -1;
        long Established(string name) =>
            connections is not null && _sources.PortOf(name) is { } port ? connections.GetValueOrDefault(port) : -1;
        var battle = Established("Battle");
        var bound = arena?.Connections ?? -1;
        var values = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["schema"] = Schema,
            ["unixTime"] = now.ToUnixTimeSeconds(),
            ["pid"] = Environment.ProcessId,
            ["uptimeSeconds"] = (long)Math.Max(0, (now - _startedAt).TotalSeconds),
            ["intervalSeconds"] = (long)Math.Ceiling(_interval.TotalSeconds),
            ["arenaBattles"] = arena?.Running ?? -1,
            ["arenaFinishing"] = arena?.Finishing ?? -1,
            ["arenaStuck"] = arena?.Stuck ?? -1,
            ["arenaSeats"] = arena?.Seats ?? -1,
            ["arenaOldestSeconds"] = arena?.OldestRunningSeconds ?? -1,
            ["arenaConnections"] = bound,
            ["battleConnections"] = battle,
            ["soloBattleConnections"] = battle < 0 || bound < 0 ? -1 : Math.Max(0, battle - bound),
            ["resultsPending"] = _sources.ResultsPending() ?? -1,
            ["gameConnections"] = Established("Game"),
            ["loginConnections"] = Established("Login"),
            ["launcherPort"] = Port("Launcher"),
            ["loginPort"] = Port("Login"),
            ["gamePort"] = Port("Game"),
            ["battlePort"] = Port("Battle"),
        };
        var running = new[] { values["arenaBattles"], values["arenaFinishing"], values["battleConnections"] };
        values["battleRunning"] = running.Any(value => value != 0) ? 1 : 0;
        if (_extra is not null)
        {
            foreach (var key in _extra.Keys)
                values[key] = _extra.Value(key);
            if (_extra.RunningKeys.Any(key => values[key] != 0))
                values["battleRunning"] = 1;
        }
        return values;
    }

    internal static string Format(IReadOnlyDictionary<string, long> values) => Format(values, Keys);

    /// <summary>The file's text for <paramref name="keys"/>: <see cref="Keys"/>, then the extra keys of a Battle process.</summary>
    internal static string Format(IReadOnlyDictionary<string, long> values, IReadOnlyList<string> keys)
    {
        var text = new StringBuilder(640).Append("{\n");
        for (var index = 0; index < keys.Count; index++)
        {
            var key = keys[index];
            var value = values[key];
            text.Append("  \"").Append(key).Append("\": ")
                .Append(key == "battleRunning" ? value != 0 ? "true" : "false" : value.ToString(CultureInfo.InvariantCulture))
                .Append(index + 1 < keys.Count ? ",\n" : "\n");
        }
        return text.Append("}\n").ToString();
    }

    internal static void WriteWhole(string path, string text)
    {
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(50);
            }
        }
    }

    private void Failed(string what, Exception exception)
    {
        Interlocked.Increment(ref _failures);
        if (_budget.Take(out var more))
            _warn($"Status file {Path} {what} ({exception.GetType().Name}: {exception.Message}); the next try is in " +
                $"{_interval.TotalSeconds:0.#} s" + (more > 0 ? $"; {more} more failures since the last line." : "."));
    }

    private void Run()
    {
        do
        {
            WriteOnce();
        }
        while (!_quit.Wait(_interval));
    }

    private static void Replace(StatusFile? writer)
    {
        StatusFile? previous;
        lock (Gate)
        {
            previous = _installed;
            _installed = writer;
        }
        previous?.Dispose();
    }

    /// <summary>Established TCP connections by local port in this network namespace (on Linux /proc/net/tcp and tcp6).</summary>
    internal static IReadOnlyDictionary<int, int> ConnectionsByPort()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The connections are read on Linux and Windows only.");
        var counts = new Dictionary<int, int>();
        foreach (var connection in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            if (connection.State == TcpState.Established)
                counts[connection.LocalEndPoint.Port] = counts.GetValueOrDefault(connection.LocalEndPoint.Port) + 1;
        return counts;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (Volatile.Read(ref _started) != 0 && _thread != Thread.CurrentThread)
            _thread.Join();
        _quit.Dispose();
    }
}

/// <summary>Keys a status file writes after its own (<see cref="StatusFile.Keys"/>): the Battle process's link.</summary>
internal interface IStatusExtra
{
    IReadOnlyList<string> Keys { get; }

    IReadOnlyList<string> RunningKeys { get; }

    long Value(string key);
}

/// <summary>The Arena matches as the status file counts them.</summary>
internal readonly record struct ArenaCounts(int Running, int Finishing, int Stuck, int Seats, int Connections, long OldestRunningSeconds);

/// <summary>What the status file counts; null is a count that could not be read.</summary>
internal interface IStatusSources
{
    ArenaCounts? Arena(DateTimeOffset now);

    long? ResultsPending();

    IReadOnlyDictionary<int, int>? Connections();

    int? PortOf(string service);
}

/// <summary>The counts read from the server's own registries, read-only.</summary>
internal sealed class RegistrySources(IReadOnlyList<ServePort>? ports, Func<IReadOnlyDictionary<int, int>> connections,
    Action<string> warn) : IStatusSources
{
    private const BindingFlags Statics = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly ConcurrentDictionary<(int, int, long), (ArenaMatch, int)>? Seats =
        typeof(ArenaBattleRegistry).GetField("Seats", Statics)?.GetValue(null) as ConcurrentDictionary<(int, int, long), (ArenaMatch, int)>;

    private static readonly ICollection? Bound = typeof(ArenaBattleRegistry).GetField("ByConnection", Statics)?.GetValue(null) as ICollection;

    private static readonly ICollection? ArenaResults = typeof(ArenaBattleResults).GetField("Pending", Statics)?.GetValue(null) as ICollection;

    private static readonly ICollection? CampaignResults =
        typeof(CampaignBattleResults).GetField("Pending", Statics)?.GetValue(null) as ICollection;

    private readonly Dictionary<ArenaMatch, DateTimeOffset> _firstSeen = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ArenaMatch, DateTimeOffset> _finishingSince = new(ReferenceEqualityComparer.Instance);
    private readonly WarnBudget _budget = new(SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
    private readonly LineGuard _lines = new();
    private long _connectionFailures;

    /// <summary>Connection lists that could not be read.</summary>
    public long ConnectionFailures => Interlocked.Read(ref _connectionFailures);

    /// <summary>The registries not found by their names, or null when every one is.</summary>
    public static string? Missing
    {
        get
        {
            var missing = new List<string>(4);
            if (Seats is null) missing.Add("ArenaBattleRegistry.Seats");
            if (Bound is null) missing.Add("ArenaBattleRegistry.ByConnection");
            if (ArenaResults is null) missing.Add("ArenaBattleResults.Pending");
            if (CampaignResults is null) missing.Add("CampaignBattleResults.Pending");
            return missing.Count == 0 ? null : string.Join(", ", missing);
        }
    }

    public ArenaCounts? Arena(DateTimeOffset now)
    {
        if (Seats is null || Bound is null)
            return null;
        var seats = new Dictionary<ArenaMatch, int>(ReferenceEqualityComparer.Instance);
        foreach (var (_, (match, _)) in Seats)
            seats[match] = seats.GetValueOrDefault(match) + 1;
        foreach (var gone in _firstSeen.Keys.Where(match => !seats.ContainsKey(match)).ToArray())
            _firstSeen.Remove(gone);
        foreach (var gone in _finishingSince.Keys.Where(match => !seats.ContainsKey(match)).ToArray())
            _finishingSince.Remove(gone);
        int running = 0, finishing = 0, stuck = 0, seated = 0;
        var oldest = TimeSpan.Zero;
        foreach (var (match, count) in seats)
        {
            if (match.Outcome is not null)
            {
                // Results take two minutes; seats still registered long after the outcome are a match whose stop never ran.
                if (!_finishingSince.TryGetValue(match, out var since))
                    _finishingSince[match] = since = now;
                if (now - since >= StatusFile.StuckAfter)
                    stuck++;
                else
                    finishing++;
                continue;
            }
            if (!_firstSeen.TryGetValue(match, out var first))
                _firstSeen[match] = first = now;
            var age = now - first;
            if (age >= StatusFile.StuckAfter)
            {
                stuck++;
                continue;
            }
            running++;
            seated += count;
            if (age > oldest)
                oldest = age;
        }
        return new ArenaCounts(running, finishing, stuck, seated, Bound.Count, (long)oldest.TotalSeconds);
    }

    public long? ResultsPending() => ArenaResults is null || CampaignResults is null ? null : ArenaResults.Count + CampaignResults.Count;

    public IReadOnlyDictionary<int, int>? Connections()
    {
        try
        {
            return connections();
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException or IOException or
                                              UnauthorizedAccessException)
        {
            Interlocked.Increment(ref _connectionFailures);
            if (_budget.Take(out var more))
                LineGuard.Of(warn, _lines)($"Status file: the connections could not be read ({exception.GetType().Name}: {exception.Message}); written as -1" +
                    (more > 0 ? $"; {more} more since the last line." : "."));
            return null;
        }
    }

    public int? PortOf(string service) => ports?.FirstOrDefault(port => port.Name == service) is { Name: not null } found ? found.Port : null;
}
