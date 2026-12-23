using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Legacy.Server.Battle;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Runtime;

public static class GameControl
{
    public const string ThreadName = "game control";
    public const string BattleThreadName = "game control (Battle process)";
    public const int Version = 1;

    /// <summary>The requests directory on Linux.</summary>
    public const string LinuxRequestsDirectory = "/var/lib/legacy-control/requests";

    /// <summary>Elsewhere: this directory beside the town's status.json.</summary>
    public const string OtherRequestsName = "control-requests";

    public const string ResultsName = "control-results.json";
    public const string MaintenanceName = "maintenance.json";
    public const string HandoffName = "control-battle.json";
    public const string HandoffAnswerName = "control-battle-done.json";

    public const int MaximumRequestBytes = 4096;
    public const int MaximumResults = 50;
    public const int MaximumText = 200;
    public const int MaximumTarget = 32;
    public const int MaximumIssuedBy = 32;
    public const int MaximumPerRound = 16;
    public const int MaximumBattles = 50;
    public const int MaximumBattlePlayers = 8;
    public const int MaximumLogins = 8192;
    public const int MaximumHandoff = 50;
    public const int MaximumHandoffBytes = 64 * 1024;

    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan BattlePoll = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan MaximumAhead = TimeSpan.FromSeconds(30);

    /// <summary>How long the town waits for the Battle process's answer to a kick.</summary>
    public static readonly TimeSpan BattleAnswerWait = TimeSpan.FromSeconds(2);

    /// <summary>The chat sink's command answer.</summary>
    public const ushort NoticeOpcode = 0x6A4E;

    /// <summary>A code vt[10] sends to its default case and the command table does not hold: the text alone, colour 0x3F.</summary>
    public const ushort NoticeCode = 0x0062;

    /// <summary>01:01 result 0xFFFF6332: text 0x133 (maintenance), login state 0x1E, then the title screen.</summary>
    public const int MaintenanceResult = -40142;

    private static readonly object Gate = new();
    private static ControlTown? _town;
    private static ControlBattle? _battle;
    private static IControlTargets? _targets;
    private static volatile bool _active;
    private static volatile bool _maintenance;

    /// <summary>The first test of every hook: false until a start under files.</summary>
    public static bool Active => _active;

    /// <summary>The Login read loop's test: true while the town's maintenance is on.</summary>
    public static bool RefusesLogins => _maintenance;

    /// <summary>ServerHost, before the persistence layer wraps the storage.</summary>
    public static void UseStorage(IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        IControlTargets? targets = repository is Persistence.Postgres.PostgresGameRepository postgres
            ? new Persistence.Postgres.PostgresControlTargets(postgres.CreateGameControlSource())
            : null;
        IControlTargets? before;
        lock (Gate)
        {
            before = _targets;
            _targets = targets;
        }
        before?.Dispose();
    }

    /// <summary>The town's start (ServerHost).</summary>
    public static void StartTown(ControlChannelTestingRule rule, TestingOptions testing, GameConnectionRegistry connections)
    {
        Check(rule);
        ArgumentNullException.ThrowIfNull(testing);
        ArgumentNullException.ThrowIfNull(connections);
        UseTown(null);
        if (rule == ControlChannelTestingRule.Off)
            return;
        var stateDirectory = OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("STATE_DIRECTORY");
        var town = TownDirectory(testing.StatusFilePath);
        var separate = testing.BattleProcess == BattleProcessTestingRule.Separate ||
            testing.BattleProcessPve == BattleProcessPveTestingRule.Separate;
        var paths = new ControlPaths(RequestsDirectoryHook ?? RequestsDirectory(town), town,
            separate ? BattleDirectoryFromTown(town, stateDirectory) : null);
        IControlTargets? targets;
        lock (Gate)
            targets = _targets;
        var channel = new ControlTown(paths, targets, connections, () => DateTime.UtcNow, ConsoleLog.Info, ConsoleLog.Warning);
        UseTown(channel);
        channel.Start();
        ConsoleLog.Info(channel.StartLine());
    }

    /// <summary>The Battle process's start (BattleHost).</summary>
    public static void StartBattle(ControlChannelTestingRule rule, string? statusFilePath, string? stateDirectory)
    {
        Check(rule);
        UseBattle(null);
        if (rule == ControlChannelTestingRule.Off)
            return;
        var town = TownDirectoryFromBattle(statusFilePath, stateDirectory);
        var own = Path.GetDirectoryName(BattleRoleOps.StatusPathFor(statusFilePath, stateDirectory)) ?? ".";
        var battle = new ControlBattle(Path.Combine(town, HandoffName), Path.Combine(own, HandoffAnswerName), DateTime.UtcNow,
            static characterId => BattleConnectionRetirement.Retire(characterId, TimeSpan.Zero), () => DateTime.UtcNow,
            ConsoleLog.Info, ConsoleLog.Warning);
        UseBattle(battle);
        battle.Start();
        ConsoleLog.Info($"Game control (Battle process): kicks from {battle.HandoffPath} every {BattlePoll.TotalSeconds:0.##} s " +
            $"(each closes the Battle connections of the account's characters here), answers in {battle.AnswerPath}.");
    }

    private static void Check(ControlChannelTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.controlChannel must be off or files; the configuration gives {rule:D}.");
    }

    /// <summary>The town's directory: the one of its status.json.</summary>
    internal static string TownDirectory(string? statusFilePath) =>
        Path.GetDirectoryName(StatusFile.PathFor(statusFilePath)) ?? ".";

    /// <summary>The requests directory.</summary>
    internal static string RequestsDirectory(string townDirectory) =>
        OperatingSystem.IsWindows() ? Path.Combine(townDirectory, OtherRequestsName) : LinuxRequestsDirectory;

    /// <summary>
    /// The Battle process's directory as the town finds it: under systemd the sibling legacy-battle; otherwise <c>battle</c> beside the
    /// town's status.json, as that method does.
    /// </summary>
    internal static string BattleDirectoryFromTown(string townDirectory, string? stateDirectory) =>
        First(stateDirectory) is { } state ? Path.Combine(Parent(state), "legacy-battle") : Path.Combine(townDirectory, "battle");

    /// <summary>
    /// The town's directory as the Battle process finds it: the configured status file's; under systemd (the Battle process's
    /// STATE_DIRECTORY, /var/lib/legacy-battle) the sibling legacy.
    /// </summary>
    internal static string TownDirectoryFromBattle(string? statusFilePath, string? stateDirectory)
    {
        if (!string.IsNullOrWhiteSpace(statusFilePath))
            return Path.GetDirectoryName(Path.GetFullPath(statusFilePath)) ?? ".";
        if (!OperatingSystem.IsWindows() && First(stateDirectory) is { } state)
            return Path.Combine(Parent(state), "legacy");
        return Path.GetDirectoryName(StatusFile.PathFor(null, null)) ?? ".";
    }

    /// <summary>
    /// The unit's own state directory (systemd joins several with ':'); none on Windows, as <see cref="StatusFile.PathFor(string?)"/>.
    /// </summary>
    private static string? First(string? stateDirectory) =>
        !OperatingSystem.IsWindows() && stateDirectory?.Split(':')[0] is { Length: > 0 } first ? first : null;

    private static string Parent(string directory) =>
        Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))) ?? Path.GetPathRoot(Path.GetFullPath(directory)) ?? "/";

    // ---- hooks of the Login read loop

    /// <summary>The Login read loop's maintenance test: an account login with its sequence.</summary>
    public static bool Refuses(ushort opcode, byte[] packet) => opcode == (ushort)LoginOpcode.AccountLogin && packet.Length >= 6;

    /// <summary>01:01 answered -40142 (the client's maintenance message), the session left without an account.</summary>
    public static byte[] MaintenanceRefusal(LoginSessionContext session, byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(packet);
        session.AccountId = 0;
        session.EulaAccepted = false;
        session.AdvertisedSlotIds.Clear();
        var reply = BuildMaintenanceRefusal(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2, 4)));
        try
        {
            Volatile.Read(ref _town)?.CountRefusal();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A line that cannot be written never changes the answer.
        }
        return reply;
    }

    /// <summary>01 01 | sequence | -40142: the refusal's 10 bytes.</summary>
    internal static byte[] BuildMaintenanceRefusal(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)LoginOpcode.AccountLogin);
        writer.WriteInt32(sequence);
        writer.WriteInt32(MaintenanceResult);
        return writer.ToArray();
    }

    /// <summary>The Login read loop, after its answer: an account login answered 1 is followed for a kick.</summary>
    public static void AfterLogin(LoginSessionContext session, ushort opcode, byte[] response)
    {
        if (opcode != (ushort)LoginOpcode.AccountLogin || Volatile.Read(ref _town) is not { } town)
            return;
        try
        {
            town.LoginAnswered(session, response);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            town.CountFault();
        }
    }

    /// <summary>The end of a Login connection.</summary>
    public static void LoginClosed(LoginSessionContext session)
    {
        if (Volatile.Read(ref _town) is not { } town)
            return;
        try
        {
            town.LoginEnded(session);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            town.CountFault();
        }
    }

    // ---- the online file (OnlinePlayers' header)

    /// <summary>The root fields of <c>online.json</c> under files.</summary>
    internal static void WriteOnlineRoot(Utf8JsonWriter json, string process, ICollection<OnlineConnection> connections)
    {
        List<OnlineBattle> battles;
        try
        {
            battles = BattlesOf(connections);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            battles = [];
        }
        if (process == OnlinePlayers.TownProcess)
            json.WriteBoolean("maintenance", _maintenance);
        json.WriteStartArray("battles");
        foreach (var battle in battles)
        {
            json.WriteStartObject();
            json.WriteString("mode", battle.Mode);
            json.WriteString("place", battle.Place);
            json.WriteStartArray("players");
            foreach (var name in battle.Players)
                json.WriteStringValue(name);
            json.WriteEndArray();
            json.WriteString("startedAtUtc", OnlineRegistry.Time(battle.Started));
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    internal static List<OnlineBattle> BattlesOf(IEnumerable<OnlineConnection> connections)
    {
        var groups = new Dictionary<object, (string Mode, string Place, DateTime Started, List<(long Order, string Name)> Players)>();
        foreach (var connection in connections)
        {
            var state = connection.State;
            if (state.Where != OnlinePlayers.WhereBattle)
                continue;
            object key;
            string mode, place;
            if (connection.Match is { } match)
            {
                key = match;
                mode = ModeOf(match.Rules.Mode);
                place = MeleeMaps.NameOf(match.Rules.Map);
            }
            else if (connection.Admission is { } admission && state.Place.StartsWith("Campaign", StringComparison.Ordinal))
            {
                key = (admission.RoomId, admission.Generation);
                mode = "Campaign";
                place = state.Place;
            }
            else
            {
                key = connection.Key;
                mode = "Tutorial";
                place = state.Place.Length > 0 ? state.Place : "Tutorial";
            }
            if (!groups.TryGetValue(key, out var group))
            {
                if (groups.Count >= MaximumBattles * 4)
                    continue;
                group = (mode, place, state.Since, new List<(long Order, string Name)>());
            }
            if (state.Since < group.Started)
                group.Started = state.Since;
            if (!string.IsNullOrEmpty(state.Character))
                group.Players.Add((connection.Order, OnlinePlayers.Clip(state.Character)));
            groups[key] = group;
        }
        return [.. groups.Values
            .OrderBy(group => group.Started)
            .Take(MaximumBattles)
            .Select(group => new OnlineBattle(group.Mode, group.Place, group.Started,
                [.. group.Players.OrderBy(player => player.Order).Select(player => player.Name).Distinct(StringComparer.Ordinal).Take(MaximumBattlePlayers)]))];
    }

    /// <summary>The battle mode of an Arena match (<see cref="PvpKind"/>: 16 Arena, 1 Melee Confront, 0 Mock Confront).</summary>
    internal static string ModeOf(byte mode) => mode switch
    {
        16 => "Arena",
        1 => "Confront",
        0 => "Mock",
        _ => $"PvP {mode}",
    };

    // ---- the announcement

    /// <summary>6A4E | u32 0 | u16 <see cref="NoticeCode"/> | no name, NUL | u16 0 | the text, NUL.</summary>
    internal static byte[] BuildNotice(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ControlTown.IsPrintableAscii(text, 1, MaximumText))
            throw new ArgumentException("An announcement holds 1..200 printable ASCII characters.", nameof(text));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(NoticeOpcode);
        writer.WriteInt32(0);
        writer.WriteUInt16(NoticeCode);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteBytes(Encoding.ASCII.GetBytes(text));
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>The notice to every Game connection with a character; how many it was pushed to.</summary>
    internal static int Announce(string text)
    {
        var packet = BuildNotice(text);
        var sent = 0;
        foreach (var peer in ScenePresence.ChatRoster(0, out _))
        {
            if (ScenePresence.TryPush(peer.ConnectionId, [packet], null))
                sent++;
        }
        return sent;
    }

    // ---- installation

    internal static void UseTown(ControlTown? town)
    {
        ControlTown? before;
        lock (Gate)
        {
            before = _town;
            Volatile.Write(ref _town, town);
            _maintenance = town?.MaintenanceOn ?? false;
            _active = town is not null || _battle is not null;
        }
        before?.Dispose();
    }

    internal static void UseBattle(ControlBattle? battle)
    {
        ControlBattle? before;
        lock (Gate)
        {
            before = _battle;
            Volatile.Write(ref _battle, battle);
            _active = _town is not null || battle is not null;
        }
        before?.Dispose();
    }

    /// <summary>The town's maintenance as its channel changes it.</summary>
    internal static void SetMaintenance(ControlTown town, bool on)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_town, town))
                _maintenance = on;
        }
    }

    /// <summary>Stops both sides and drops the lookup.</summary>
    internal static void Reset()
    {
        UseTown(null);
        UseBattle(null);
        IControlTargets? before;
        lock (Gate)
        {
            before = _targets;
            _targets = null;
        }
        before?.Dispose();
    }

    internal static string? RequestsDirectoryHook { get; set; }
}

/// <summary>One battle of <c>online.json</c>.</summary>
internal readonly record struct OnlineBattle(string Mode, string Place, DateTime Started, string[] Players);

/// <summary>An account a kick names: its id, its name and its characters.</summary>
internal sealed record ControlTarget(int AccountId, string Account, int[] Characters)
{
    /// <summary>
    /// The characters of different accounts that have the name (testing.sameName retail), as "name.suffix"; then nobody is kicked.
    /// </summary>
    public string[] Several { get; init; } = [];
}

/// <summary>The kick's name lookup: a character name first, then an account name; null when neither exists.</summary>
internal interface IControlTargets : IDisposable
{
    ControlTarget? Find(string name);
}

/// <summary>One answer of <c>control-results.json</c>.</summary>
internal sealed record ControlResult(string Id, string Command, bool Ok, string Detail, DateTime At);

/// <summary>A request that passed every check.</summary>
internal sealed record ControlRequest(string Id, string Command, DateTime IssuedAt, string Target, string Text, bool On);

/// <summary>A kick handed to the Battle process.</summary>
internal sealed record ControlKick(string Id, int AccountId, int[] Characters, DateTime At);

/// <summary>The town's files: the requests directory, its own directory and the Battle process's (null: no Battle process).</summary>
internal sealed record ControlPaths(string Requests, string Town, string? Battle)
{
    public string Results => Path.Combine(Town, GameControl.ResultsName);
    public string Maintenance => Path.Combine(Town, GameControl.MaintenanceName);
    public string Handoff => Path.Combine(Town, GameControl.HandoffName);
    public string? HandoffAnswer => Battle is null ? null : Path.Combine(Battle, GameControl.HandoffAnswerName);
}

internal sealed class ControlTown : IDisposable
{
    private static readonly string[] TimeFormats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 8, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };

    private readonly ControlPaths _paths;
    private readonly IControlTargets? _targets;
    private readonly GameConnectionRegistry? _connections;
    private readonly Func<DateTime> _clock;
    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly WarnBudget _budget = new(SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
    private readonly WarnBudget _refusalLines = new(TimeSpan.FromSeconds(10), Stopwatch.GetTimestamp);
    private readonly ConcurrentDictionary<long, LoginSessionContext> _logins = new();
    private readonly List<ControlResult> _results = [];
    private readonly List<ControlKick> _handoff = [];
    private readonly HashSet<string> _stuck = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _loginCount;
    private long _faults;
    private long _refused;
    private long _done;
    private int _started;
    private int _disposed;
    private bool _missing;
    private bool _maintenance;
    private string _maintenanceMessage = "";
    private DateTime _maintenanceSince;

    public ControlTown(ControlPaths paths, IControlTargets? targets, GameConnectionRegistry? connections, Func<DateTime> clock,
        Action<string> info, Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(warn);
        _paths = paths;
        _targets = targets;
        _connections = connections;
        _clock = clock;
        var lines = new LineGuard();
        _info = LineGuard.Of(info, lines);
        _warn = LineGuard.Of(warn, lines);
        _thread = new Thread(Run) { IsBackground = true, Name = GameControl.ThreadName };
        LoadMaintenance();
        LoadResults();
    }

    public ControlPaths Paths => _paths;
    public bool MaintenanceOn => Volatile.Read(ref _maintenance);
    public long Faults => Interlocked.Read(ref _faults);
    public long Refused => Interlocked.Read(ref _refused);
    public long Done => Interlocked.Read(ref _done);
    internal int FollowedLogins => _logins.Count;
    internal bool ThreadAlive => _thread.IsAlive;

    /// <summary>The kick's in-process Battle close.</summary>
    internal Func<int, bool> RetireBattleCharacter { get; init; } = static characterId => BattleConnectionRetirement.Retire(characterId, TimeSpan.Zero);

    /// <summary>The announcement's push.</summary>
    internal Func<string, int> Announce { get; init; } = GameControl.Announce;

    /// <summary>How long a kick waits for the Battle process's answer.</summary>
    internal TimeSpan BattleAnswerWait { get; init; } = GameControl.BattleAnswerWait;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            _thread.Start();
    }

    public string StartLine() =>
        $"Game control: requests from {_paths.Requests} every {GameControl.Poll.TotalSeconds:0.#} s (kick, announce, maintenance; " +
        $"at most {GameControl.MaximumRequestBytes / 1024} KiB, issued at most {GameControl.MaximumAge.TotalSeconds:0} s ago), answers in " +
        $"{_paths.Results}; maintenance {(MaintenanceOn ? $"is on since {OnlineRegistry.Time(_maintenanceSince)}" : "is off")} " +
        $"({_paths.Maintenance}); " +
        (_paths.Battle is null ? "no Battle process" : $"kicks to the Battle process through {_paths.Handoff}, its answers in {_paths.HandoffAnswer}") +
        $"; the kick's name lookup: {(_targets is null ? "none (it needs the PostgreSQL storage)" : "PostgreSQL")}.";

    public void CountFault() => Interlocked.Increment(ref _faults);

    public void CountRefusal()
    {
        var total = Interlocked.Increment(ref _refused);
        if (_refusalLines.Take(out var more))
            _info($"Game control: maintenance is on: an account login was answered {GameControl.MaintenanceResult} (the client's " +
                $"maintenance message); {total} since the start" + (more > 0 ? $", {more} without a line." : "."));
    }

    public void LoginAnswered(LoginSessionContext session, byte[] response)
    {
        var accepted = session.AccountId > 0 && response is { Length: >= 10 } &&
            BinaryPrimitives.ReadUInt16BigEndian(response) == (ushort)LoginOpcode.AccountLogin &&
            BinaryPrimitives.ReadInt32BigEndian(response.AsSpan(6, 4)) == 1;
        if (!accepted)
        {
            if (_logins.TryRemove(session.ConnectionId, out _))
                Interlocked.Decrement(ref _loginCount);
            return;
        }
        if (_logins.ContainsKey(session.ConnectionId))
        {
            _logins[session.ConnectionId] = session;
            return;
        }
        if (Interlocked.Increment(ref _loginCount) > GameControl.MaximumLogins)
        {
            Interlocked.Decrement(ref _loginCount);
            return;
        }
        if (!_logins.TryAdd(session.ConnectionId, session))
            Interlocked.Decrement(ref _loginCount);
    }

    public void LoginEnded(LoginSessionContext session)
    {
        if (_logins.TryRemove(session.ConnectionId, out _))
            Interlocked.Decrement(ref _loginCount);
    }

    /// <summary>The answers held now, newest first.</summary>
    internal ControlResult[] Results()
    {
        lock (_gate)
            return [.. _results];
    }

    /// <summary>One round: the directory, at most <see cref="GameControl.MaximumPerRound"/> requests, the answers.</summary>
    internal int RunOnce()
    {
        string[] names;
        try
        {
            if (!Directory.Exists(_paths.Requests))
            {
                if (!_missing)
                {
                    _missing = true;
                    _warn($"Game control: the requests directory {_paths.Requests} is not there; it is checked again every " +
                        $"{GameControl.Poll.TotalSeconds:0.#} s (made by the tool that sends the requests).");
                }
                return 0;
            }
            if (_missing)
            {
                _missing = false;
                _info($"Game control: the requests directory {_paths.Requests} is there now.");
            }
            names = [.. Directory.EnumerateFiles(_paths.Requests)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name) && name[0] != '.' && !_stuck.Contains(name))
                .Select(name => name!)
                .Order(StringComparer.Ordinal)
                .Take(GameControl.MaximumPerRound)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot be listed", exception);
            return 0;
        }
        var taken = 0;
        foreach (var name in names)
        {
            ControlResult? result;
            try
            {
                result = Take(name);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                CountFault();
                result = new ControlResult("", "", false, $"refused: the game failed ({exception.GetType().Name})", _clock());
            }
            if (result is null)
                continue;
            taken++;
            Record(result);
        }
        if (taken > 0)
            WriteResults();
        return taken;
    }

    /// <summary>One request file: read, checked, deleted, done; null when it went away before it was read.</summary>
    private ControlResult? Take(string name)
    {
        var path = Path.Combine(_paths.Requests, name);
        var info = new FileInfo(path);
        FileAttributes attributes;
        long length;
        try
        {
            if (!info.Exists)
                return null;
            attributes = info.Attributes;
            length = info.Length;
        }
        catch (IOException)
        {
            return null;
        }
        byte[] bytes = [];
        string? refusal = null;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            refusal = "not a regular file";
        else if (length > GameControl.MaximumRequestBytes)
            refusal = $"larger than {GameControl.MaximumRequestBytes} bytes";
        else
        {
            try
            {
                bytes = ReadAtMost(path, GameControl.MaximumRequestBytes + 1);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                refusal = $"the game cannot read it ({exception.GetType().Name})";
            }
            if (bytes.Length > GameControl.MaximumRequestBytes)
                refusal = $"larger than {GameControl.MaximumRequestBytes} bytes";
        }
        var now = _clock();
        string id = "", command = "";
        ControlRequest? request = null;
        if (refusal is null)
            request = Parse(bytes, now, out id, out command, out refusal);
        else if (bytes.Length is > 0 and <= GameControl.MaximumRequestBytes)
            (id, command) = Header(bytes);
        if (request is not null && Known(request.Id))
        {
            refusal = "duplicate id";
            request = null;
        }
        // Deleted before it is done: a request is never done twice, whatever happens next.
        if (!Delete(path, name))
            return new ControlResult(id, command, false, "refused: the game cannot delete the request (the service's settings)", now);
        if (request is null)
        {
            _info($"Game control: {Clean(name, 64)}: refused ({refusal}).");
            return new ControlResult(id, command, false, "refused: " + refusal, now);
        }
        var (ok, detail) = Execute(request);
        Interlocked.Increment(ref _done);
        _info($"Game control: {request.Command} {Short(request.Id)}: {(ok ? "done" : "refused")} ({detail}).");
        return new ControlResult(request.Id, request.Command, ok, Clean(detail, GameControl.MaximumText), _clock());
    }

    private bool Delete(string path, string name)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _stuck.Add(name);
            if (_stuck.Count > 4096)
                _stuck.Clear();
            Failed($"cannot delete {name}", exception);
            return false;
        }
    }

    /// <summary>The id and the command of a request that failed its checks, when they can be read.</summary>
    private static (string Id, string Command) Header(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(WithoutBom(bytes), JsonOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ("", "");
            var id = root.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String && IsId(idValue.GetString()) ? idValue.GetString()! : "";
            var command = root.TryGetProperty("command", out var commandValue) && commandValue.ValueKind == JsonValueKind.String &&
                IsPrintableAscii(commandValue.GetString(), 1, 16) ? commandValue.GetString()! : "";
            return (id, command);
        }
        catch (JsonException)
        {
            return ("", "");
        }
    }

    /// <summary>Every check of the contract; null and the reason when one fails.</summary>
    internal static ControlRequest? Parse(byte[] bytes, DateTime now, out string id, out string command, out string? refusal)
    {
        id = "";
        command = "";
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(WithoutBom(bytes), JsonOptions);
        }
        catch (JsonException)
        {
            refusal = "not JSON";
            return null;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                refusal = "not a JSON object";
                return null;
            }
            // The id and the command first, so that every answer names them when they can be read.
            if (root.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String && IsId(idValue.GetString()))
                id = idValue.GetString()!;
            if (root.TryGetProperty("command", out var commandValue) && commandValue.ValueKind == JsonValueKind.String &&
                IsPrintableAscii(commandValue.GetString(), 1, 16))
                command = commandValue.GetString()!;
            if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != GameControl.Version)
            {
                refusal = "not version 1";
                return null;
            }
            if (id.Length == 0)
            {
                refusal = "no id of 32 hex digits";
                return null;
            }
            if (command is not ("kick" or "announce" or "maintenance"))
            {
                refusal = "unknown command";
                return null;
            }
            if (!root.TryGetProperty("issuedAtUtc", out var issuedValue) || issuedValue.ValueKind != JsonValueKind.String ||
                !DateTime.TryParseExact(issuedValue.GetString(), TimeFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var issued))
            {
                refusal = "no issuedAtUtc";
                return null;
            }
            if (now - issued > GameControl.MaximumAge)
            {
                refusal = $"issued more than {GameControl.MaximumAge.TotalSeconds:0} s ago";
                return null;
            }
            if (issued - now > GameControl.MaximumAhead)
            {
                refusal = $"issued more than {GameControl.MaximumAhead.TotalSeconds:0} s ahead";
                return null;
            }
            if (!root.TryGetProperty("issuedBy", out var byValue) || byValue.ValueKind != JsonValueKind.String ||
                byValue.GetString() is not { Length: > 0 and <= GameControl.MaximumIssuedBy } by || !by.All(char.IsAsciiDigit))
            {
                refusal = "no issuedBy";
                return null;
            }
            if (!root.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Object)
            {
                refusal = "no args";
                return null;
            }
            switch (command)
            {
                case "kick":
                    if (!args.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.String ||
                        !IsTarget(target.GetString()))
                    {
                        refusal = $"the target must be 1-{GameControl.MaximumTarget} characters without control characters";
                        return null;
                    }
                    refusal = null;
                    return new ControlRequest(id, command, issued, target.GetString()!, "", false);
                case "announce":
                    if (!args.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String ||
                        !IsPrintableAscii(text.GetString(), 1, GameControl.MaximumText))
                    {
                        refusal = $"the text must be 1-{GameControl.MaximumText} printable ASCII characters";
                        return null;
                    }
                    refusal = null;
                    return new ControlRequest(id, command, issued, "", text.GetString()!, false);
                default:
                    if (!args.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        refusal = "on must be true or false";
                        return null;
                    }
                    var message = "";
                    if (args.TryGetProperty("message", out var messageValue))
                    {
                        if (messageValue.ValueKind != JsonValueKind.String || !IsPrintableAscii(messageValue.GetString(), 0, GameControl.MaximumText))
                        {
                            refusal = $"the message must be 0-{GameControl.MaximumText} printable ASCII characters";
                            return null;
                        }
                        message = messageValue.GetString()!;
                    }
                    refusal = null;
                    return new ControlRequest(id, command, issued, "", message, on.GetBoolean());
            }
        }
    }

    private (bool Ok, string Detail) Execute(ControlRequest request) => request.Command switch
    {
        "kick" => Kick(request),
        "announce" => AnnounceText(request),
        _ => Maintenance(request),
    };

    private (bool, string) Kick(ControlRequest request)
    {
        if (_targets is null)
            return (false, "the kick needs the PostgreSQL storage (no name lookup)");
        ControlTarget? target;
        try
        {
            target = _targets.Find(request.Target);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            CountFault();
            return (false, $"the name lookup failed ({exception.GetType().Name})");
        }
        if (target is null)
            return (false, "unknown target");
        if (target.Several.Length > 0)
            return (false, $"{target.Several.Length} characters have that name: {string.Join(", ", target.Several)}");
        var closed = 0;
        foreach (var (connectionId, session) in _logins)
        {
            if (session.AccountId != target.AccountId)
                continue;
            if (_logins.TryRemove(connectionId, out _))
                Interlocked.Decrement(ref _loginCount);
            session.RetireConnection?.Invoke();
            closed++;
        }
        closed += _connections?.RetireAccount(target.AccountId) ?? 0;
        foreach (var characterId in target.Characters)
        {
            if (characterId > 0 && RetireBattleCharacter(characterId))
                closed++;
        }
        var note = "";
        if (_paths.Battle is not null)
        {
            var answer = HandOff(new ControlKick(request.Id, target.AccountId, target.Characters, _clock()));
            if (answer is { } more)
                closed += more;
            else
                note = "; the Battle process did not answer";
        }
        return (true, $"kicked {closed} session(s) of account {Clean(target.Account, GameControl.MaximumTarget)}{note}");
    }

    private (bool, string) AnnounceText(ControlRequest request)
    {
        var sent = Announce(request.Text);
        return (true, $"announced to {sent} player(s) in town (a player in a battle does not get it)");
    }

    private (bool, string) Maintenance(ControlRequest request)
    {
        var was = MaintenanceOn;
        var now = _clock();
        try
        {
            WriteMaintenance(request.On, request.Text, was == request.On ? _maintenanceSince : now, request.Id);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot keep the maintenance state", exception);
            return (false, $"the maintenance state cannot be written ({exception.GetType().Name})");
        }
        if (was != request.On)
            _maintenanceSince = now;
        _maintenanceMessage = request.Text;
        Volatile.Write(ref _maintenance, request.On);
        GameControl.SetMaintenance(this, request.On);
        return (true, was == request.On
            ? $"maintenance was already {(request.On ? "on" : "off")}"
            : request.On ? "maintenance on (new account logins get the client's maintenance message)" : "maintenance off");
    }

    // ---- the Battle process's hand-off

    /// <summary>The kick in the hand-off file, then the Battle process's answer: how many it closed, null when none came.</summary>
    private int? HandOff(ControlKick kick)
    {
        var now = _clock();
        _handoff.RemoveAll(item => now - item.At > GameControl.MaximumAge);
        _handoff.Insert(0, kick);
        if (_handoff.Count > GameControl.MaximumHandoff)
            _handoff.RemoveRange(GameControl.MaximumHandoff, _handoff.Count - GameControl.MaximumHandoff);
        try
        {
            StatusFile.WriteWhole(_paths.Handoff, HandoffText(now, _handoff));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot hand a kick to the Battle process", exception);
            return null;
        }
        var watch = Stopwatch.StartNew();
        do
        {
            if (ReadAnswer(_paths.HandoffAnswer!, kick.Id) is { } closed)
                return closed;
        }
        while (watch.Elapsed < BattleAnswerWait && !_quit.Wait(TimeSpan.FromMilliseconds(100)));
        return ReadAnswer(_paths.HandoffAnswer!, kick.Id);
    }

    internal static string HandoffText(DateTime now, IEnumerable<ControlKick> kicks)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", GameControl.Version);
            json.WriteString("writtenAtUtc", OnlineRegistry.Time(now));
            json.WriteStartArray("kicks");
            foreach (var kick in kicks)
            {
                json.WriteStartObject();
                json.WriteString("id", kick.Id);
                json.WriteNumber("accountId", kick.AccountId);
                json.WriteStartArray("characters");
                foreach (var characterId in kick.Characters)
                    json.WriteNumberValue(characterId);
                json.WriteEndArray();
                json.WriteString("atUtc", OnlineRegistry.Time(kick.At));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    private static int? ReadAnswer(string path, string id)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var bytes = ReadAtMost(path, GameControl.MaximumHandoffBytes + 1);
            if (bytes.Length > GameControl.MaximumHandoffBytes)
                return null;
            using var document = JsonDocument.Parse(bytes, JsonOptions);
            if (!document.RootElement.TryGetProperty("kicks", out var kicks) || kicks.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var item in kicks.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var itemId) &&
                    itemId.ValueKind == JsonValueKind.String && itemId.ValueEquals(id) &&
                    item.TryGetProperty("closed", out var closed) && closed.ValueKind == JsonValueKind.Number &&
                    closed.TryGetInt32(out var count) && count >= 0)
                    return count;
            }
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- the answers and the maintenance state

    private bool Known(string id)
    {
        lock (_gate)
            return _results.Any(result => string.Equals(result.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private void Record(ControlResult result)
    {
        lock (_gate)
        {
            _results.Insert(0, result);
            if (_results.Count > GameControl.MaximumResults)
                _results.RemoveRange(GameControl.MaximumResults, _results.Count - GameControl.MaximumResults);
        }
    }

    private void WriteResults()
    {
        try
        {
            StatusFile.WriteWhole(_paths.Results, ResultsText(_clock(), Results()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot write the answers", exception);
        }
    }

    internal static string ResultsText(DateTime now, IReadOnlyList<ControlResult> results)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", GameControl.Version);
            json.WriteString("writtenAtUtc", OnlineRegistry.Time(now));
            json.WriteStartArray("results");
            foreach (var result in results)
            {
                json.WriteStartObject();
                json.WriteString("id", result.Id);
                json.WriteString("command", result.Command);
                json.WriteBoolean("ok", result.Ok);
                json.WriteString("detail", result.Detail);
                json.WriteString("atUtc", OnlineRegistry.Time(result.At));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    /// <summary>The answers an earlier start left (they also refuse a request id again); none when the file is not readable.</summary>
    private void LoadResults()
    {
        try
        {
            if (!File.Exists(_paths.Results))
                return;
            var bytes = ReadAtMost(_paths.Results, 256 * 1024 + 1);
            if (bytes.Length > 256 * 1024)
                return;
            using var document = JsonDocument.Parse(bytes, JsonOptions);
            if (!document.RootElement.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in list.EnumerateArray())
            {
                if (_results.Count == GameControl.MaximumResults)
                    break;
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !item.TryGetProperty("detail", out var detail) || detail.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("atUtc", out var at) || at.ValueKind != JsonValueKind.String ||
                    !DateTime.TryParseExact(at.GetString(), TimeFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when))
                    continue;
                _results.Add(new ControlResult(Clean(id.GetString(), 64), Clean(command.GetString(), 16), ok.GetBoolean(),
                    Clean(detail.GetString(), GameControl.MaximumText), when));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _results.Clear();
            _warn($"Game control: the answers of an earlier start ({_paths.Results}) cannot be read ({exception.GetType().Name}); they start empty.");
        }
    }

    private void LoadMaintenance()
    {
        try
        {
            if (!File.Exists(_paths.Maintenance))
                return;
            var bytes = ReadAtMost(_paths.Maintenance, 64 * 1024 + 1);
            if (bytes.Length > 64 * 1024)
                throw new InvalidDataException("larger than 64 KiB");
            using var document = JsonDocument.Parse(bytes, JsonOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != GameControl.Version ||
                !root.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("not version 1 with on");
            _maintenance = on.GetBoolean();
            _maintenanceMessage = root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? Clean(message.GetString(), GameControl.MaximumText)
                : "";
            _maintenanceSince = root.TryGetProperty("sinceUtc", out var since) && since.ValueKind == JsonValueKind.String &&
                DateTime.TryParseExact(since.GetString(), TimeFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var sinceUtc)
                ? sinceUtc
                : _clock();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or
                                              InvalidOperationException)
        {
            _maintenance = false;
            _warn($"Game control: the maintenance state {_paths.Maintenance} cannot be read ({exception.GetType().Name}: " +
                $"{exception.Message}); maintenance stays off.");
        }
    }

    private void WriteMaintenance(bool on, string message, DateTime since, string id)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", GameControl.Version);
            json.WriteBoolean("on", on);
            json.WriteString("message", message);
            json.WriteString("sinceUtc", OnlineRegistry.Time(since));
            json.WriteString("id", id);
            json.WriteEndObject();
        }
        StatusFile.WriteWhole(_paths.Maintenance, Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n");
    }

    internal string MaintenanceMessage => _maintenanceMessage;

    // ---- text checks

    internal static bool IsPrintableAscii(string? text, int minimum, int maximum) =>
        text is not null && text.Length >= minimum && text.Length <= maximum && text.All(c => c is >= ' ' and <= '~');

    private static bool IsId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigit);

    private static bool IsTarget(string? target) =>
        target is { Length: > 0 and <= GameControl.MaximumTarget } && !target.Any(c => char.IsControl(c) || char.IsSurrogate(c)) &&
        target.Trim().Length == target.Length;

    /// <summary>Printable ASCII only (anything else '?'), at most <paramref name="maximum"/> characters.</summary>
    internal static string Clean(string? text, int maximum)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var clean = new StringBuilder(Math.Min(text.Length, maximum));
        foreach (var c in text)
        {
            if (clean.Length == maximum)
                break;
            clean.Append(c is >= ' ' and <= '~' ? c : '?');
        }
        return clean.ToString();
    }

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;

    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes.AsMemory(3) : bytes;

    internal static byte[] ReadAtMost(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[limit];
        var read = 0;
        while (read < limit)
        {
            var count = stream.Read(buffer, read, limit - read);
            if (count == 0)
                break;
            read += count;
        }
        return buffer.AsSpan(0, read).ToArray();
    }

    private void Failed(string what, Exception exception)
    {
        Interlocked.Increment(ref _faults);
        if (_budget.Take(out var more))
            _warn($"Game control: {what} ({exception.GetType().Name}: {exception.Message})" +
                (more > 0 ? $"; {more} more failures since the last line." : "."));
    }

    private void Run()
    {
        do
        {
            try
            {
                RunOnce();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Failed("a round failed", exception);
            }
        }
        while (!_quit.Wait(GameControl.Poll));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (Volatile.Read(ref _started) != 0 && _thread != Thread.CurrentThread)
            _thread.Join(TimeSpan.FromSeconds(10));
    }
}

/// <summary>The Battle process's side.</summary>
internal sealed class ControlBattle : IDisposable
{
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 8, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };
    private static readonly string[] TimeFormats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];

    private readonly DateTime _started;
    private readonly Func<int, bool> _retire;
    private readonly Func<DateTime> _clock;
    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly WarnBudget _budget = new(SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();
    private readonly List<(string Id, int Closed, DateTime At)> _answers = [];
    private (long Ticks, long Length) _stamp = (-1, -1);
    private DateTime _lastRead = DateTime.MinValue;
    private long _closed;
    private int _startedThread;
    private int _disposed;

    public ControlBattle(string handoffPath, string answerPath, DateTime started, Func<int, bool> retire, Func<DateTime> clock,
        Action<string> info, Action<string> warn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handoffPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(answerPath);
        ArgumentNullException.ThrowIfNull(retire);
        ArgumentNullException.ThrowIfNull(clock);
        HandoffPath = Path.GetFullPath(handoffPath);
        AnswerPath = Path.GetFullPath(answerPath);
        _started = started;
        _retire = retire;
        _clock = clock;
        var lines = new LineGuard();
        _info = LineGuard.Of(info, lines);
        _warn = LineGuard.Of(warn, lines);
        _thread = new Thread(Run) { IsBackground = true, Name = GameControl.BattleThreadName };
    }

    public string HandoffPath { get; }
    public string AnswerPath { get; }
    public long Closed => Interlocked.Read(ref _closed);
    internal bool ThreadAlive => _thread.IsAlive;

    public void Start()
    {
        if (Interlocked.Exchange(ref _startedThread, 1) == 0)
            _thread.Start();
    }

    /// <summary>One round: the hand-off when it changed (or every 5 s), its new kicks, the answers.</summary>
    internal int RunOnce()
    {
        var info = new FileInfo(HandoffPath);
        if (!info.Exists)
            return 0;
        var now = _clock();
        var stamp = (info.LastWriteTimeUtc.Ticks, info.Length);
        if (stamp == _stamp && now - _lastRead < TimeSpan.FromSeconds(5))
            return 0;
        _stamp = stamp;
        _lastRead = now;
        if (info.Length > GameControl.MaximumHandoffBytes)
            return 0;
        byte[] bytes;
        try
        {
            bytes = ControlTown.ReadAtMost(HandoffPath, GameControl.MaximumHandoffBytes + 1);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot read the town's kicks", exception);
            return 0;
        }
        var kicks = new List<(string Id, int AccountId, int[] Characters)>();
        try
        {
            using var document = JsonDocument.Parse(bytes, JsonOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != GameControl.Version ||
                !root.TryGetProperty("kicks", out var list) || list.ValueKind != JsonValueKind.Array)
                return 0;
            foreach (var item in list.EnumerateArray())
            {
                if (kicks.Count == GameControl.MaximumHandoff)
                    break;
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    id.GetString() is not { Length: 32 } kickId || _seen.Contains(kickId) ||
                    !item.TryGetProperty("accountId", out var account) || account.ValueKind != JsonValueKind.Number ||
                    !account.TryGetInt32(out var accountId) || accountId <= 0 ||
                    !item.TryGetProperty("characters", out var characters) || characters.ValueKind != JsonValueKind.Array ||
                    !item.TryGetProperty("atUtc", out var at) || at.ValueKind != JsonValueKind.String ||
                    !DateTime.TryParseExact(at.GetString(), TimeFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when))
                    continue;
                // A kick of before this process started, or too old, is not this process's: its connections are newer.
                if (when < _started.AddSeconds(-2) || now - when > GameControl.MaximumAge)
                    continue;
                var ids = new List<int>(4);
                foreach (var character in characters.EnumerateArray())
                {
                    if (ids.Count == 16)
                        break;
                    if (character.ValueKind == JsonValueKind.Number && character.TryGetInt32(out var characterId) && characterId > 0)
                        ids.Add(characterId);
                }
                kicks.Add((kickId, accountId, [.. ids]));
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            Failed("cannot read the town's kicks", exception);
            return 0;
        }
        foreach (var (id, accountId, characters) in kicks)
        {
            var closed = 0;
            foreach (var characterId in characters)
            {
                if (_retire(characterId))
                    closed++;
            }
            Interlocked.Add(ref _closed, closed);
            Remember(id);
            _answers.Insert(0, (id, closed, _clock()));
            if (_answers.Count > GameControl.MaximumHandoff)
                _answers.RemoveRange(GameControl.MaximumHandoff, _answers.Count - GameControl.MaximumHandoff);
            _info($"Game control (Battle process): kick {id[..8]} of account {accountId}: {closed} Battle connection(s) closed.");
        }
        if (kicks.Count > 0)
            WriteAnswers();
        return kicks.Count;
    }

    private void Remember(string id)
    {
        if (!_seen.Add(id))
            return;
        _seenOrder.Enqueue(id);
        while (_seenOrder.Count > 256)
            _seen.Remove(_seenOrder.Dequeue());
    }

    private void WriteAnswers()
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", GameControl.Version);
            json.WriteString("writtenAtUtc", OnlineRegistry.Time(_clock()));
            json.WriteStartArray("kicks");
            foreach (var (id, closed, at) in _answers)
            {
                json.WriteStartObject();
                json.WriteString("id", id);
                json.WriteNumber("closed", closed);
                json.WriteString("atUtc", OnlineRegistry.Time(at));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        try
        {
            StatusFile.WriteWhole(AnswerPath, Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Failed("cannot write the answers to the town", exception);
        }
    }

    private void Failed(string what, Exception exception)
    {
        if (_budget.Take(out var more))
            _warn($"Game control (Battle process): {what} ({exception.GetType().Name}: {exception.Message})" +
                (more > 0 ? $"; {more} more failures since the last line." : "."));
    }

    private void Run()
    {
        do
        {
            try
            {
                RunOnce();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Failed("a round failed", exception);
            }
        }
        while (!_quit.Wait(GameControl.BattlePoll));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (Volatile.Read(ref _startedThread) != 0 && _thread != Thread.CurrentThread)
            _thread.Join(TimeSpan.FromSeconds(10));
    }
}
