using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Login;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Runtime;

public static class OnlinePlayers
{
    public const string FileName = "online.json";
    public const string ThreadName = "online file";
    public const int Version = 1;

    /// <summary>Activities kept for each player.</summary>
    public const int RecentLimit = 10;

    /// <summary>The file at most; the player list is cut to fit and <c>"truncated": true</c> says so.</summary>
    public const int MaximumBytes = 256 * 1024;

    /// <summary>Connections followed at most; a connection past it is not followed (counted).</summary>
    public const int MaximumConnections = 8192;

    /// <summary>Accounts whose activities are kept at most; past it the oldest without a connection are dropped.</summary>
    public const int MaximumAccounts = 4096;

    /// <summary>A name, a place or a detail at most (characters).</summary>
    public const int MaximumText = 64;

    public const string TownProcess = "town";
    public const string BattleProcess = "battle";

    public const string WhereLogin = "login";
    public const string WhereLobby = "lobby";
    public const string WhereTown = "town";
    public const string WhereBattle = "battle";

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private static readonly object Gate = new();
    private static OnlineRegistry? _registry;
    private static OnlineFileWriter? _writer;
    private static volatile bool _active;

    /// <summary>The first test of every hook: false until a start under write.</summary>
    public static bool Active => _active;

    /// <summary>The start of a process (the town's ServerHost, the Battle process's BattleHost).</summary>
    public static void Start(OnlineFileTestingRule rule, string process, string statusPath, WorldSnapshot? world)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.onlineFile must be off or write; the configuration gives {rule:D}.");
        ArgumentException.ThrowIfNullOrWhiteSpace(process);
        ArgumentException.ThrowIfNullOrWhiteSpace(statusPath);
        Use(null, null);
        if (rule == OnlineFileTestingRule.Off)
            return;
        var path = PathFor(statusPath);
        var registry = new OnlineRegistry(process, ScenesOf(world), () => DateTime.UtcNow);
        var writer = new OnlineFileWriter(registry, path, Interval, ConsoleLog.Warning);
        Use(registry, writer);
        writer.Start();
        ConsoleLog.Info(StartLine(path, process));
    }

    /// <summary>The start's line.</summary>
    public static string StartLine(string path, string process) =>
        $"Online file: {path} every {Interval.TotalSeconds:0} s ({process} process: who is connected, where (login, lobby, town, " +
        $"battle) and since when, the last {RecentLimit} activities of each player, in memory only; at most {MaximumBytes / 1024} KiB; " +
        "no address, password or chat text).";

    /// <summary><c>online.json</c> in the directory of a status file's path.</summary>
    public static string PathFor(string statusPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(statusPath)) ?? ".", FileName);

    /// <summary>The Login read loop, after its answer to a request (any opcode).</summary>
    public static void AfterLogin(LoginSessionContext session, ushort opcode, byte[] packet, byte[] reply)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.AfterLogin(session, opcode, packet, reply);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>The end of a Login connection.</summary>
    public static void LoginClosed(LoginSessionContext session)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.LoginClosed(session);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>
    /// The Game read loop, after each processed packet (<paramref name="characterBefore"/>: the session's character before it).
    /// </summary>
    public static void AfterGame(GameSessionContext session, int characterBefore, ReadOnlySpan<byte> packet)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.AfterGame(session, characterBefore, packet);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>The end of a Game connection.</summary>
    public static void GameClosed(GameSessionContext session)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.GameClosed(session);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary><see cref="GameConnectionRegistry.TryRetire"/>: the source Game connection of a Battle login is retired.</summary>
    public static void GameRetiredForBattle(BattleAdmission admission)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.GameRetiredForBattle(admission);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>The Battle read loop, once: the first packet after which the session has its admission.</summary>
    public static void BattleAdmitted(BattleSessionContext session)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.BattleAdmitted(session);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>The end of a Battle connection.</summary>
    public static void BattleClosed(BattleSessionContext session)
    {
        var registry = Volatile.Read(ref _registry);
        if (registry is null)
            return;
        try
        {
            registry.BattleClosed(session);
        }
        catch (Exception)
        {
            registry.CountFault();
        }
    }

    /// <summary>Installs a registry and its writer (null: none, the hooks off) and stops the ones before.</summary>
    internal static void Use(OnlineRegistry? registry, OnlineFileWriter? writer)
    {
        OnlineFileWriter? before;
        lock (Gate)
        {
            before = _writer;
            _active = false;
            Volatile.Write(ref _registry, registry);
            _writer = writer;
            _active = registry is not null;
        }
        before?.Dispose();
    }

    /// <summary>The places of the configured scenes by key.</summary>
    internal static IReadOnlyDictionary<int, OnlineScene> ScenesOf(WorldSnapshot? world)
    {
        var scenes = new Dictionary<int, OnlineScene>();
        if (world is null)
            return scenes;
        foreach (var scene in world.Scenes)
            scenes[scene.Key] = new OnlineScene(PlaceOf(scene.Id), scene.Kind is SceneKind.QuestRoom or SceneKind.NativeBattleRoom or
                SceneKind.BattlePreparation or SceneKind.NativeBattleResults, scene.Kind == SceneKind.NativeBattleResults);
        return scenes;
    }

    /// <summary>
    /// A scene's place as the file shows it: its id in words (<c>wei-west-plaza</c>: Wei West Plaza), with the scenes whose id names
    /// something else.
    /// </summary>
    internal static string PlaceOf(string id)
    {
        if (id.StartsWith("house", StringComparison.OrdinalIgnoreCase))
            return "House";
        switch (id.ToLowerInvariant())
        {
            case "first-battle-preparation":
                return "Battle room";
            case "campaign-war-council":
                return "War Council";
            case "battle-results":
                return "Results";
        }
        var words = id.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]);
        return Clip(string.Join(' ', words));
    }

    /// <summary>At most <see cref="MaximumText"/> characters; a control character becomes a space, a lone surrogate '?'.</summary>
    internal static string Clip(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var clean = new StringBuilder(Math.Min(text.Length, MaximumText));
        for (var index = 0; index < text.Length && clean.Length < MaximumText; index++)
        {
            var c = text[index];
            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) &&
                clean.Length + 2 <= MaximumText)
            {
                clean.Append(c).Append(text[++index]);
                continue;
            }
            clean.Append(char.IsSurrogate(c) ? '?' : char.IsControl(c) ? ' ' : c);
        }
        return clean.ToString();
    }
}

/// <summary>A configured scene as the file shows it.</summary>
internal readonly record struct OnlineScene(string Place, bool Lobby, bool Results);

/// <summary>Where one connection stands; one immutable value, replaced whole.</summary>
internal sealed record OnlineState(string Where, string Place, DateTime Since, int CharacterId, string? Character);

/// <summary>One activity of a player.</summary>
internal sealed record OnlineActivity(long Sequence, DateTime At, string What, string Detail);

/// <summary>One followed connection.</summary>
internal sealed class OnlineConnection(long key, int accountId, long order)
{
    private OnlineState _state = new(OnlinePlayers.WhereLogin, "", DateTime.MinValue, 0, null);
    private volatile bool _retiredForBattle;

    public long Key { get; } = key;
    public int AccountId { get; } = accountId;
    public long Order { get; } = order;

    public OnlineState State
    {
        get => Volatile.Read(ref _state);
        set => Volatile.Write(ref _state, value);
    }

    /// <summary>The scene the Game connection stood in at its last packet (its read loop only).</summary>
    public int SceneKey { get; set; }

    /// <summary>The Game connection was retired for a Battle login: its close is no disconnect of the player.</summary>
    public bool RetiredForBattle
    {
        get => _retiredForBattle;
        set => _retiredForBattle = value;
    }

    /// <summary>The Battle connection's admission and, for an Arena match, the match and the seat.</summary>
    public BattleAdmission? Admission { get; init; }
    public ArenaMatch? Match { get; init; }
    public int Participant { get; init; } = -1;
}

/// <summary>A player's name, characters and activities.</summary>
internal sealed class OnlineAccount
{
    private readonly OnlineActivity?[] _ring = new OnlineActivity?[OnlinePlayers.RecentLimit];
    private long _next;
    private long _lastSeen;
    private string _name = "";
    private (int Id, string Name)[] _characters = [];

    public string Name
    {
        get => Volatile.Read(ref _name);
        set => Volatile.Write(ref _name, value);
    }

    /// <summary>Ticks of the last activity (the eviction's order).</summary>
    public long LastSeen => Interlocked.Read(ref _lastSeen);

    public void Add(DateTime at, string what, string detail)
    {
        var sequence = Interlocked.Increment(ref _next);
        Volatile.Write(ref _ring[(int)((sequence - 1) % _ring.Length)], new OnlineActivity(sequence, at, what, OnlinePlayers.Clip(detail)));
        Interlocked.Exchange(ref _lastSeen, at.Ticks);
    }

    /// <summary>The kept activities, newest first.</summary>
    public OnlineActivity[] Recent()
    {
        var kept = new List<OnlineActivity>(_ring.Length);
        for (var index = 0; index < _ring.Length; index++)
        {
            if (Volatile.Read(ref _ring[index]) is { } activity)
                kept.Add(activity);
        }
        kept.Sort(static (a, b) => b.Sequence.CompareTo(a.Sequence));
        return [.. kept.Take(OnlinePlayers.RecentLimit)];
    }

    public void UseCharacters((int Id, string Name)[] characters) => Volatile.Write(ref _characters, characters);

    public void NoteCharacter(int id, string name)
    {
        if (id <= 0 || string.IsNullOrEmpty(name) || CharacterName(id) == name)
            return;
        var known = Volatile.Read(ref _characters);
        var next = known.Where(item => item.Id != id).Take(LoginWireCodec.CharacterSlotCount * 2 - 1).Append((id, name)).ToArray();
        Volatile.Write(ref _characters, next);
    }

    public string? CharacterName(int id)
    {
        foreach (var (known, name) in Volatile.Read(ref _characters))
        {
            if (known == id)
                return name;
        }
        return null;
    }
}

/// <summary>The connections and the players of one process.</summary>
internal sealed class OnlineRegistry
{
    private const long LoginKind = 1L << 56;
    private const long GameKind = 2L << 56;
    private const long BattleKind = 3L << 56;
    private const int NameFieldLength = 31; // LoginWireCodec.BuildPrimaryRecord: two u32 ids, then the name in 31 bytes
    private const int PrimaryPrefixLength = 8 + NameFieldLength;
    private const int PrimaryOriginOffset = PrimaryPrefixLength + 1, PrimaryServerIdOffset = PrimaryOriginOffset + 4;

    private readonly ConcurrentDictionary<long, OnlineConnection> _connections = new();
    private readonly ConcurrentDictionary<int, OnlineAccount> _accounts = new();
    private readonly ConcurrentDictionary<(int Character, int Room, long Generation), long> _battles = new();
    private readonly IReadOnlyDictionary<int, OnlineScene> _scenes;
    private readonly Func<DateTime> _clock;
    private int _connectionCount;
    private int _accountCount;
    private long _order;
    private long _faults;
    private long _refused;

    public OnlineRegistry(string process, IReadOnlyDictionary<int, OnlineScene> scenes, Func<DateTime> clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(process);
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(clock);
        Process = process;
        _scenes = scenes;
        _clock = clock;
    }

    public string Process { get; }

    /// <summary>Hook calls that failed.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>Connections not followed because <see cref="OnlinePlayers.MaximumConnections"/> were.</summary>
    public long Refused => Interlocked.Read(ref _refused);

    /// <summary>Connections followed now.</summary>
    public int Connections => Volatile.Read(ref _connectionCount);

    /// <summary>Accounts whose activities are kept now.</summary>
    public int Accounts => Volatile.Read(ref _accountCount);

    public void CountFault() => Interlocked.Increment(ref _faults);

    public void AfterLogin(LoginSessionContext session, ushort opcode, byte[] packet, byte[] reply)
    {
        switch ((LoginOpcode)opcode)
        {
            case LoginOpcode.AccountLogin:
            {
                if (session.AccountId <= 0 || !Answered(reply, LoginOpcode.AccountLogin, 1))
                    return;
                var now = _clock();
                var account = Account(session.AccountId);
                if (AccountNameOf(packet) is { Length: > 0 } name)
                    account.Name = OnlinePlayers.Clip(name);
                var connection = new OnlineConnection(Key(LoginKind, session.ConnectionId), session.AccountId, NextOrder())
                {
                    State = new OnlineState(OnlinePlayers.WhereLogin, "", now, 0, null),
                };
                if (Put(connection))
                    account.Add(now, "login", "");
                return;
            }
            case LoginOpcode.CharacterData:
                if (session.AccountId > 0 && CharactersOf(reply) is { } characters)
                    Account(session.AccountId).UseCharacters(characters);
                return;
            case LoginOpcode.CharacterSelection or LoginOpcode.AlternateCharacterSelection:
            {
                if (session.AccountId <= 0 || packet.Length < 10 || !Answered(reply, (LoginOpcode)opcode, 0))
                    return;
                var characterId = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(6, 4));
                var account = Account(session.AccountId);
                var name = account.CharacterName(characterId);
                if (_connections.TryGetValue(Key(LoginKind, session.ConnectionId), out var connection) &&
                    connection.AccountId == session.AccountId)
                    connection.State = connection.State with { CharacterId = characterId, Character = name };
                account.Add(_clock(), "select_character", name ?? "");
                return;
            }
        }
    }

    public void LoginClosed(LoginSessionContext session) => Remove(Key(LoginKind, session.ConnectionId));

    public void AfterGame(GameSessionContext session, int characterBefore, ReadOnlySpan<byte> packet)
    {
        var characterId = session.CharacterId;
        if (characterId <= 0 || session.AccountId <= 0)
            return;
        if (!_connections.TryGetValue(Key(GameKind, session.ConnectionId), out var connection) || characterBefore != characterId ||
            connection.AccountId != session.AccountId)
        {
            EnterGame(session);
            return;
        }
        var scene = session.CurrentSceneKey;
        if (scene != connection.SceneKey)
            SceneChanged(connection, scene);
        if (packet.Length < 2)
            return;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            Panel(connection.AccountId, BinaryPrimitives.ReadUInt16BigEndian(packet[6..]));
        else if (opcode == GameOpcode.MailInbox)
            Account(connection.AccountId).Add(_clock(), "open_mail", "");
    }

    public void GameClosed(GameSessionContext session)
    {
        if (Remove(Key(GameKind, session.ConnectionId)) is not { } connection || connection.RetiredForBattle)
            return;
        Account(connection.AccountId).Add(_clock(), "disconnect", connection.State.Place);
    }

    public void GameRetiredForBattle(BattleAdmission admission)
    {
        if (admission.AccountId <= 0)
            return;
        if (_connections.TryGetValue(Key(GameKind, admission.SourceConnectionId), out var source))
            source.RetiredForBattle = true;
        // A Battle login of this process already wrote its enter_battle (the Battle read loop's own admission).
        if (_battles.ContainsKey((admission.CharacterId, admission.RoomId, admission.Generation)))
            return;
        var place = ArenaBattleRegistry.TryGet(admission, out var match, out _) ? OnlinePlayers.Clip(match.Rules.Name)
            : CampaignBattleRegistry.TryGet(admission, out var plan) ? $"Campaign {plan.Campaign}" : "";
        Account(admission.AccountId).Add(_clock(), "enter_battle", place);
    }

    public void BattleAdmitted(BattleSessionContext session)
    {
        if (session.Admission is not { AccountId: > 0 } admission)
            return;
        var now = _clock();
        var account = Account(admission.AccountId);
        var character = account.CharacterName(admission.CharacterId);
        ArenaMatch? match = null;
        var participant = -1;
        string place;
        if (ArenaBattleRegistry.TryGet(admission, out var arena, out var seat))
        {
            match = arena;
            participant = seat;
            place = OnlinePlayers.Clip(arena.Rules.Name);
            foreach (var player in arena.Participants)
            {
                if (player.Index != seat || string.IsNullOrEmpty(player.Name))
                    continue;
                character ??= OnlinePlayers.Clip(SeatName(player));
                account.NoteCharacter(admission.CharacterId, character);
            }
        }
        else if (CampaignBattleRegistry.TryGet(admission, out var plan))
            place = $"Campaign {plan.Campaign}";
        else
            place = "Tutorial";
        var key = Key(BattleKind, session.ConnectionId);
        var connection = new OnlineConnection(key, admission.AccountId, NextOrder())
        {
            Admission = admission,
            Match = match,
            Participant = participant,
            State = new OnlineState(OnlinePlayers.WhereBattle, place, now, admission.CharacterId, character),
        };
        if (!Put(connection))
            return;
        _battles[(admission.CharacterId, admission.RoomId, admission.Generation)] = key;
        account.Add(now, "enter_battle", place);
    }

    public void BattleClosed(BattleSessionContext session)
    {
        if (Remove(Key(BattleKind, session.ConnectionId)) is not { } connection)
            return;
        if (connection.Admission is { } admission)
            _battles.TryRemove(new KeyValuePair<(int, int, long), long>((admission.CharacterId, admission.RoomId, admission.Generation), connection.Key));
        var place = connection.State.Place;
        var outcome = OutcomeOf(connection, session);
        Account(connection.AccountId).Add(_clock(), "leave_battle", outcome.Length == 0 ? place : $"{place}, {outcome}");
    }

    public string Format(DateTime now, out int players, out bool truncated)
    {
        var shown = new Dictionary<int, OnlineConnection>();
        foreach (var (_, connection) in _connections)
        {
            if (connection.AccountId <= 0)
                continue;
            if (!shown.TryGetValue(connection.AccountId, out var other) || Newer(connection, other))
                shown[connection.AccountId] = connection;
        }
        var fragments = new List<string>(shown.Count);
        var buffer = new ArrayBufferWriter<byte>(1024);
        var used = Header(now, truncated: false).Length + Footer.Length;
        truncated = false;
        foreach (var (accountId, connection) in shown.OrderBy(item => item.Key))
        {
            buffer.Clear();
            using (var json = new Utf8JsonWriter(buffer))
                WritePlayer(json, accountId, connection);
            var fragment = Encoding.UTF8.GetString(buffer.WrittenSpan);
            if (used + Encoding.UTF8.GetByteCount(fragment) + 2 > OnlinePlayers.MaximumBytes)
            {
                truncated = true;
                break;
            }
            used += Encoding.UTF8.GetByteCount(fragment) + 2;
            fragments.Add(fragment);
        }
        players = fragments.Count;
        var text = new StringBuilder(used + 16).Append(Header(now, truncated));
        for (var index = 0; index < fragments.Count; index++)
            text.Append(fragments[index]).Append(index + 1 < fragments.Count ? ",\n" : "\n");
        return text.Append(Footer).ToString();
    }

    /// <summary>
    /// The writer's round: past <see cref="OnlinePlayers.MaximumAccounts"/> the accounts without a connection that were seen longest ago
    /// go.
    /// </summary>
    public void Sweep()
    {
        if (Volatile.Read(ref _accountCount) <= OnlinePlayers.MaximumAccounts)
            return;
        var live = new HashSet<int>();
        foreach (var (_, connection) in _connections)
            live.Add(connection.AccountId);
        var drop = Volatile.Read(ref _accountCount) - OnlinePlayers.MaximumAccounts * 7 / 8;
        foreach (var (accountId, account) in _accounts.Where(item => !live.Contains(item.Key)).OrderBy(item => item.Value.LastSeen).ToArray())
        {
            if (drop <= 0)
                break;
            if (_accounts.TryRemove(new KeyValuePair<int, OnlineAccount>(accountId, account)))
            {
                Interlocked.Decrement(ref _accountCount);
                drop--;
            }
        }
    }

    internal static string Time(DateTime at) =>
        DateTime.SpecifyKind(at, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private const string Footer = "]}\n";

    private string Header(DateTime now, bool truncated)
    {
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", OnlinePlayers.Version);
            json.WriteString("writtenAtUtc", Time(now));
            json.WriteString("process", Process);
            json.WriteBoolean("truncated", truncated);
            if (GameControl.Active) GameControl.WriteOnlineRoot(json, Process, _connections.Values);
            json.WriteStartArray("players");
            json.Flush();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    private void WritePlayer(Utf8JsonWriter json, int accountId, OnlineConnection connection)
    {
        var state = connection.State;
        var account = _accounts.TryGetValue(accountId, out var known) ? known : null;
        json.WriteStartObject();
        json.WriteNumber("accountId", accountId);
        json.WriteString("account", account?.Name ?? "");
        if (state.CharacterId > 0)
            json.WriteNumber("characterId", state.CharacterId);
        else
            json.WriteNull("characterId");
        var character = state.Character ?? (state.CharacterId > 0 ? account?.CharacterName(state.CharacterId) : null);
        if (character is null)
            json.WriteNull("character");
        else
            json.WriteString("character", character);
        json.WriteString("where", state.Where);
        json.WriteString("place", state.Place);
        json.WriteString("sinceUtc", Time(state.Since));
        json.WriteStartArray("recent");
        foreach (var activity in account?.Recent() ?? [])
        {
            json.WriteStartObject();
            json.WriteString("atUtc", Time(activity.At));
            json.WriteString("what", activity.What);
            json.WriteString("detail", activity.Detail);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>The shown connection of an account: the one whose place changed last (a later one on a tie).</summary>
    private static bool Newer(OnlineConnection candidate, OnlineConnection other)
    {
        var a = candidate.State.Since;
        var b = other.State.Since;
        return a > b || (a == b && candidate.Order > other.Order);
    }

    private void EnterGame(GameSessionContext session)
    {
        var now = _clock();
        var scene = session.CurrentSceneKey;
        var (place, lobby, results) = SceneOf(scene);
        var account = Account(session.AccountId);
        var connection = new OnlineConnection(Key(GameKind, session.ConnectionId), session.AccountId, NextOrder())
        {
            SceneKey = scene,
            State = new OnlineState(lobby ? OnlinePlayers.WhereLobby : OnlinePlayers.WhereTown, place, now, session.CharacterId,
                account.CharacterName(session.CharacterId)),
        };
        if (!Put(connection))
            return;
        if (results)
            account.Add(now, "battle_result", ResultOf(session));
        else
            account.Add(now, "enter_town", place);
    }

    private void SceneChanged(OnlineConnection connection, int scene)
    {
        connection.SceneKey = scene;
        var now = _clock();
        var (place, lobby, results) = SceneOf(scene);
        var where = lobby ? OnlinePlayers.WhereLobby : OnlinePlayers.WhereTown;
        var before = connection.State;
        connection.State = before with { Where = where, Place = place, Since = where == before.Where ? before.Since : now };
        Account(connection.AccountId).Add(now, lobby && !results ? "enter_room" : "enter_scene", place);
    }

    private void Panel(int accountId, ushort task)
    {
        var (what, detail) = task switch
        {
            WardrobeWireCodec.TaskId => ("open_wardrobe", ""),
            ArmoryWireCodec.TaskId => ("open_armory", ""),
            CityMarketCatalog.PurchaseTask => ("open_market", "buy"),
            CityMarketCatalog.SellItemsTask => ("open_market", "sell"),
            BlacksmithWireCodec.TemperTask or BlacksmithWireCodec.MaxTemperTask => ("open_blacksmith", "temper"),
            BlacksmithGrindingWireCodec.ExpertGrindingTask => ("open_blacksmith", "grinding"),
            CityMarketWindowWireCodec.BrokerWeaponsTask or CityMarketWindowWireCodec.BrokerGearTask or
                CityMarketWindowWireCodec.BrokerItemsTask => ("open_broker", ""),
            CityAntiquesCatalog.ItemsTask or CityAntiquesCatalog.GemsTask => ("open_antiques", ""),
            ForgeWireCodec.AddElementTask or ForgeWireCodec.OreTask => ("open_forge", ""),
            LoomWireCodec.ElementTask => ("open_loom", ""),
            _ => ((string?)null, ""),
        };
        if (what is not null)
            Account(accountId).Add(_clock(), what, detail);
    }

    private (string Place, bool Lobby, bool Results) SceneOf(int key)
    {
        if (_scenes.TryGetValue(key, out var scene))
            return (scene.Place, scene.Lobby, scene.Results);
        return (key == 0 ? "" : $"scene 0x{key:X8}", false, false);
    }

    /// <summary>A Results return's battle, from what the Game login attached (Arena/Confront or Campaign); else "Results".</summary>
    private static string ResultOf(GameSessionContext session)
    {
        if (ArenaResultsProtocol.TryGet(session, out var arena))
            return $"{ModeName(arena.Mode)} {(arena.IsVictory ? "victory" : arena.IsDraw ? "draw" : "defeat")}, {arena.Knockouts} K.O.";
        if (CampaignResultsProtocol.TryGet(session, out var campaign))
            return $"Campaign {campaign.Campaign} {(campaign.IsVictory ? "victory" : campaign.IsDefeat ? "defeat" : "draw")}, " +
                $"{campaign.KnockoutCount} K.O.";
        return "Results";
    }

    /// <summary>The PvP kind of a battle mode (16 Arena, 1 Melee Confront, 0 Mock Confront).</summary>
    private static string ModeName(byte mode)
    {
        foreach (var kind in PvpKind.All)
        {
            if (kind.BattleMode == mode)
                return kind.Name;
        }
        return $"mode {mode}";
    }

    /// <summary>
    /// How a Battle connection's battle went when its connection closes: the Arena match's outcome for the seat's team, the tutorial's own.
    /// </summary>
    private static string OutcomeOf(OnlineConnection connection, BattleSessionContext session)
    {
        if (connection.Match is { } match)
        {
            if (match.Outcome is not { } code)
                return "";
            if (code == ArenaOutcomeCode.Draw)
                return "draw";
            var winner = code is ArenaOutcomeCode.FirstTeamWins or ArenaOutcomeCode.FirstTeamScore or ArenaOutcomeCode.FirstTeamJudged ? 0 : 1;
            var team = match.Participants.FirstOrDefault(player => player.Index == connection.Participant)?.Team ?? connection.Participant % 2;
            return team == winner ? "victory" : "defeat";
        }
        return session.Outcome switch
        {
            TutorialBattleOutcome.Victory => "victory",
            TutorialBattleOutcome.TimedOut => "time out",
            _ => "",
        };
    }

    private static bool Answered(byte[]? reply, LoginOpcode opcode, int result) =>
        reply is { Length: >= 10 } && BinaryPrimitives.ReadUInt16BigEndian(reply) == (ushort)opcode &&
        BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(6, 4)) == result;

    /// <summary>The account name of a 01:01 request (as LoginProtocolProcessor reads it); the rest of the request is not read.</summary>
    internal static string AccountNameOf(byte[] packet)
    {
        var reader = new NetworkPacketReader(packet);
        return reader.TryReadUInt16(out _) && reader.TryReadInt32(out _) && reader.TryReadInt32(out _) &&
               reader.TryReadNullTerminatedUtf8(128, out var name)
            ? name
            : "";
    }

    /// <summary>A seat's name; under testing.sameName retail "name.suffix", from the character frozen at the launch.</summary>
    internal static string SeatName(ArenaParticipant player) => SameName.Retail && player.Loadout is { Character: var holder }
        ? OriginSuffix.Qualified(player.Name, holder.Origin, holder.ServerId)
        : player.Name;

    /// <summary>The characters of a 02:07 answer (LoginWireCodec.BuildCharacterData): each slot's u16 length and primary record.</summary>
    internal static (int Id, string Name)[]? CharactersOf(byte[]? reply)
    {
        if (reply is not { Length: >= 11 } || BinaryPrimitives.ReadUInt16BigEndian(reply) != (ushort)LoginOpcode.CharacterData ||
            BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(6, 4)) != 0)
            return null;
        var count = Math.Min((int)reply[10], LoginWireCodec.CharacterSlotCount);
        var offset = 11;
        var characters = new List<(int, string)>(count);
        for (var slot = 0; slot < count; slot++)
        {
            if (offset + 2 > reply.Length)
                return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(offset, 2));
            offset += 2;
            if (length == 0)
                continue;
            if (length < PrimaryPrefixLength || offset + length > reply.Length)
                return null;
            var id = BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(offset, 4));
            var field = reply.AsSpan(offset + 8, NameFieldLength);
            var end = field.IndexOf((byte)0);
            var name = Encoding.UTF8.GetString(end >= 0 ? field[..end] : field);
            // testing.characterNames client10: the record holds the first ten letters; the list keeps the whole stored name.
            if (CharacterNames.On) name = StoredCharacters.WholeName(id, name);
            // testing.sameName retail: "name.suffix" as the client shows it, from the record's origin (+40) and server id (+44).
            if (SameName.Retail && name.Length > 0 && length > PrimaryServerIdOffset)
                name = OriginSuffix.Qualified(name, BinaryPrimitives.ReadInt16BigEndian(reply.AsSpan(offset + PrimaryOriginOffset, 2)), reply[offset + PrimaryServerIdOffset]);
            if (id > 0 && name.Length > 0)
                characters.Add((id, OnlinePlayers.Clip(name)));
            offset += length;
        }
        return [.. characters];
    }

    private OnlineAccount Account(int accountId)
    {
        if (_accounts.TryGetValue(accountId, out var account))
            return account;
        var created = new OnlineAccount();
        if (_accounts.TryAdd(accountId, created))
        {
            Interlocked.Increment(ref _accountCount);
            return created;
        }
        return _accounts.TryGetValue(accountId, out account) ? account : created;
    }

    private bool Put(OnlineConnection connection)
    {
        if (_connections.ContainsKey(connection.Key))
        {
            _connections[connection.Key] = connection;
            return true;
        }
        if (Interlocked.Increment(ref _connectionCount) > OnlinePlayers.MaximumConnections)
        {
            Interlocked.Decrement(ref _connectionCount);
            Interlocked.Increment(ref _refused);
            return false;
        }
        if (!_connections.TryAdd(connection.Key, connection))
        {
            Interlocked.Decrement(ref _connectionCount);
            _connections[connection.Key] = connection;
        }
        return true;
    }

    private OnlineConnection? Remove(long key)
    {
        if (!_connections.TryRemove(key, out var connection))
            return null;
        Interlocked.Decrement(ref _connectionCount);
        return connection;
    }

    private long NextOrder() => Interlocked.Increment(ref _order);

    private static long Key(long kind, long connectionId) => kind | (connectionId & ((1L << 56) - 1));
}

/// <summary>
/// The thread of <see cref="OnlinePlayers"/>: every interval the registry's sweep and one <c>online.json</c>, whole or not at all.
/// </summary>
internal sealed class OnlineFileWriter : IDisposable
{
    private readonly OnlineRegistry _registry;
    private readonly TimeSpan _interval;
    private readonly Action<string> _warn;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly WarnBudget _budget = new(SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
    private readonly LineGuard _lines = new();
    private int _started;
    private int _disposed;
    private long _written;
    private long _failures;

    public OnlineFileWriter(OnlineRegistry registry, string path, TimeSpan interval, Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(warn);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));
        _registry = registry;
        Path = System.IO.Path.GetFullPath(path);
        _interval = interval;
        _warn = LineGuard.Of(warn, _lines);
        _thread = new Thread(Run) { IsBackground = true, Name = OnlinePlayers.ThreadName };
    }

    public string Path { get; }
    public long Written => Interlocked.Read(ref _written);
    public long Failures => Interlocked.Read(ref _failures);
    internal bool ThreadAlive => _thread.IsAlive;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            _thread.Start();
    }

    /// <summary>One sweep and one file now (the thread does this every interval).</summary>
    public bool WriteOnce()
    {
        string text;
        try
        {
            _registry.Sweep();
            text = _registry.Format(DateTime.UtcNow, out _, out _);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Failed("could not be built", exception);
            return false;
        }
        try
        {
            StatusFile.WriteWhole(Path, text);
            Interlocked.Increment(ref _written);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Failed("could not be written", exception);
            return false;
        }
    }

    private void Failed(string what, Exception exception)
    {
        Interlocked.Increment(ref _failures);
        if (_budget.Take(out var more))
            _warn($"Online file {Path} {what} ({exception.GetType().Name}: {exception.Message}); the next try is in " +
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (Volatile.Read(ref _started) != 0 && _thread != Thread.CurrentThread)
            _thread.Join(TimeSpan.FromSeconds(10));
    }
}
