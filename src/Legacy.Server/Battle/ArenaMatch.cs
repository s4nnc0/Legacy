using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle;

/// <summary>How an Arena battle ended: the 64:02 code.</summary>
public enum ArenaOutcomeCode : byte
{
    FirstTeamWins = 1,
    SecondTeamWins = 2,
    FirstTeamScore = 3,
    SecondTeamScore = 4,
    Draw = 5,
    FirstTeamJudged = 14,
    SecondTeamJudged = 15,
}

/// <summary>What one player takes from an Arena battle to Results and to its War Records.</summary>
public sealed record ArenaBattleResult(Guid MatchId, int AccountId, int CharacterId, int Team, ArenaOutcomeCode Code,
    int Knockouts, int Withdrawals, int Honor, TimeSpan Elapsed, int ReturnScene, World.SceneSpawn? ReturnSpawn,
    IReadOnlyList<ArenaResultRow> Rows)
{
    public bool IsVictory => Code is ArenaOutcomeCode.FirstTeamWins or ArenaOutcomeCode.FirstTeamScore or ArenaOutcomeCode.FirstTeamJudged
        ? Team == 0
        : Code is ArenaOutcomeCode.SecondTeamWins or ArenaOutcomeCode.SecondTeamScore or ArenaOutcomeCode.SecondTeamJudged && Team == 1;
    public bool IsDraw => Code == ArenaOutcomeCode.Draw;
    public bool IsDefeat => !IsVictory && !IsDraw;

    /// <summary>The battle mode of the match (16 Arena, 1 Melee, 0 Mock).</summary>
    public byte Mode { get; init; }

    /// <summary>The room's battlefield row (configuration wire 62).</summary>
    public byte Battlefield { get; init; }
}

/// <summary>A player's row: commander K.O.s (players defeated) and all K.O.s (players and troops).</summary>
public sealed record ArenaResultRow(int Team, int AccountId, int CharacterId, string Name, int Knockouts, int Withdrawals, int Honor)
{
    public int TotalKnockouts { get; init; } = Knockouts;

    /// <summary>Bases this player's own K.O.s took (Results "Occupy").</summary>
    public int Occupied { get; init; }

    /// <summary>Flask upgrades this player used (Results "Upgrades").</summary>
    public int Upgrades { get; init; }

    /// <summary>The weapon the player carried (Results row wire +64, the "weapon / item" line).</summary>
    public ushort WeaponId { get; init; }

    /// <summary>The special item the player carried (Results row wire +66); 0 shows "---".</summary>
    public ushort ItemId { get; init; }
}

/// <summary>Results of Arena battles handed from the Battle connection to the Game connection opened for Results.</summary>
public static class ArenaBattleResults
{
    private static readonly ConcurrentDictionary<int, ArenaBattleResult> Pending = new();

    public static void Arm(ArenaBattleResult result) => Pending[result.CharacterId] = result;

    public static bool TryTake(int accountId, int characterId, out ArenaBattleResult result)
    {
        if (Pending.TryRemove(characterId, out result!) && result.AccountId == accountId)
            return true;
        result = null!;
        return false;
    }
}

/// <summary>Pushes to Battle connections outside their own request/answer loop, in order per connection.</summary>
public static class ArenaBattleChannel
{
    /// <summary>The batches a Battle connection's queue holds at most under <see cref="BattleOutboxTestingRule.Bounded"/>.</summary>
    public const int OutboxLimit = 4096;

    private static BattleOutboxTestingRule _outboxRule = BattleOutboxTestingRule.Unbounded;

    public static BattleOutboxTestingRule OutboxRule => _outboxRule;

    /// <summary>The rule of every connection attached afterwards (set once at start).</summary>
    public static void UseOutbox(BattleOutboxTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleOutbox has an unknown value ({(int)rule}).");
        _outboxRule = rule;
    }

    /// <summary>The lines of connections closed by their queue or writer, across every connection.</summary>
    internal static readonly FaultLineBudget CloseLines = new(10, TimeSpan.FromSeconds(10));

    private sealed class Connection
    {
        public Connection(long connectionId, Func<IReadOnlyList<byte[]>, Task> send, BattleOutboxTestingRule outbox, bool contain)
        {
            Send = send;
            Bounded = outbox == BattleOutboxTestingRule.Bounded;
            Queue = Bounded
                ? Channel.CreateBounded<IReadOnlyList<byte[]>>(new BoundedChannelOptions(OutboxLimit)
                    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait })
                : Channel.CreateUnbounded<IReadOnlyList<byte[]>>(new UnboundedChannelOptions { SingleReader = true });
            if (Bounded || contain)
                Outlet = new Transport.BattleOutlet(connectionId, Condemned);
        }

        public Channel<IReadOnlyList<byte[]>> Queue { get; }
        public Func<IReadOnlyList<byte[]>, Task> Send { get; }
        public bool Bounded { get; }

        /// <summary>Under a bounded queue or faultContainment contain: how the connection is closed from outside its read loop.</summary>
        public Transport.BattleOutlet? Outlet { get; }
    }

    private sealed class Lease(long connectionId, Connection connection) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Connections.TryRemove(new KeyValuePair<long, Connection>(connectionId, connection));
            connection.Queue.Writer.TryComplete();
            if (ArenaMatch.FaultRule != FaultContainmentTestingRule.Contain)
            {
                ArenaBattleRegistry.OnConnectionClosed(connectionId);
                return;
            }
            // The Battle read loop's finally goes on to its other releases whatever the seat's leave does.
            try
            {
                ArenaBattleRegistry.OnConnectionClosed(connectionId);
            }
            catch (Exception exception) when (ArenaMatch.Containable(exception))
            {
                // A log write that throws does not leave either: the read loop's other releases follow this one.
                if (ArenaMatch.FaultLines.Admit($"Battle[{connectionId}] the seat's leave failed: {ArenaMatch.Describe(exception)} " +
                        "(faultContainment).") is { } line)
                    LastChance.GuardedLine(false, line);
            }
        }
    }

    private static readonly ConcurrentDictionary<long, Connection> Connections = new();

    public static IDisposable Attach(long connectionId, Func<IReadOnlyList<byte[]>, Task> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        var connection = new Connection(connectionId, send, _outboxRule, ArenaMatch.FaultRule == FaultContainmentTestingRule.Contain);
        Connections[connectionId] = connection;
        _ = Task.Run(() => Transport.BattleWrites.PumpAsync(connection.Queue, connection.Send, connectionId, connection.Outlet));
        return new Lease(connectionId, connection);
    }

    public static bool TrySend(long connectionId, IReadOnlyList<byte[]> packets)
    {
        if (packets.Count == 0 || !Connections.TryGetValue(connectionId, out var connection))
            return false;
        if (connection.Queue.Writer.TryWrite(packets))
            return true;
        if (!connection.Bounded)
            return false;
        // The writer may have taken batches since the refusal: one more try before the queue counts as full.
        if (connection.Queue.Reader.Count < OutboxLimit && connection.Queue.Writer.TryWrite(packets))
            return true;
        // Bounded and full (a completed queue refuses; the writer takes at most a merge's worth meanwhile): the connection goes, the others
        // are not touched.
        if (connection.Queue.Reader.Count >= OutboxLimit - Transport.BattleWrites.MaximumBatches)
            connection.Outlet!.Condemn($"its push queue reached {OutboxLimit} batches");
        return false;
    }

    /// <summary>Request a voluntary close of this particular Battle connection (Arena chat command).</summary>
    internal static bool RequestArenaExit(long connectionId) =>
        Connections.TryGetValue(connectionId, out var connection) &&
        connection.Outlet is { } outlet && outlet.Condemn("voluntary Arena exit (!endarena)");

    /// <summary>Whether the connection's queue is attached.</summary>
    internal static bool IsAttached(long connectionId) => Connections.ContainsKey(connectionId);

    /// <summary>The longest wait for a connection's queued pushes before its FIN goes anyway.</summary>
    internal static readonly TimeSpan CloseDrainLimit = TimeSpan.FromSeconds(2);

    /// <summary>The close of a seat the Battle process decides itself (its player is back in town, or its Results cannot come).</summary>
    internal static async Task<bool> CloseAfterPushesAsync(long connectionId, TimeSpan grace)
    {
        if (!Connections.TryGetValue(connectionId, out var connection) || connection.Outlet is not { KnowsStream: true } outlet)
            return false;
        var until = Environment.TickCount64 + (long)CloseDrainLimit.TotalMilliseconds;
        while (connection.Queue.Reader.Count > 0 && Environment.TickCount64 < until)
            await Task.Delay(20).ConfigureAwait(false);
        if (!outlet.ShutdownSend())
            return outlet.CloseStream();
        await Task.Delay(grace).ConfigureAwait(false);
        outlet.CloseStream();
        return true;
    }

    /// <summary>A connection whose queue overflowed or whose writer faulted too often, once: its queue ends at once.</summary>
    private static void Condemned(Transport.BattleOutlet outlet, string reason)
    {
        if (Connections.TryGetValue(outlet.ConnectionId, out var connection) && ReferenceEquals(connection.Outlet, outlet))
            connection.Queue.Writer.TryComplete();
        ThreadPool.UnsafeQueueUserWorkItem(static state => Close(state.outlet, state.reason), (outlet, reason), preferLocal: false);
    }

    /// <summary>
    /// On a pool thread: the seat's leave, then, whatever the leave did, the close of the stream; one line that says what each did.
    /// </summary>
    private static void Close(Transport.BattleOutlet outlet, string reason)
    {
        var connectionId = outlet.ConnectionId;
        string? left = null, closeFailed = null;
        var closed = false;
        try
        {
            ArenaBattleRegistry.OnConnectionClosed(connectionId);
        }
        catch (Exception exception) when (ArenaMatch.Containable(exception))
        {
            left = ArenaMatch.Describe(exception);
        }
        try
        {
            closed = outlet.CloseStream();
        }
        catch (Exception exception) when (ArenaMatch.Containable(exception))
        {
            closeFailed = ArenaMatch.Describe(exception);
        }
        var socket = closed ? "" : closeFailed is not null
            ? $"; the close of its socket failed: {closeFailed}"
            : outlet.KnowsStream ? "" : " (no write reached the socket yet; it is closed at its first write)";
        if (CloseLines.Admit($"Battle[{connectionId}] closed: {reason}; " +
                (left is null ? "the seat left the battle" : $"the seat's leave failed: {left}") + socket + ".") is { } line)
            LastChance.GuardedLine(false, line);
    }
}

/// <summary>Armed Arena battles by the admission of each player (character, room, launch generation).</summary>
public static class ArenaBattleRegistry
{
    private static readonly ConcurrentDictionary<(int Character, int Room, long Generation), (ArenaMatch Match, int Participant)> Seats = new();
    private static readonly ConcurrentDictionary<long, ArenaMatch> ByConnection = new();

    public static void Register(ArenaMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        foreach (var participant in match.Participants)
            Seats[(participant.CharacterId, match.RoomId, match.Generation)] = (match, participant.Index);
        match.Start();
    }

    public static bool TryGet(BattleAdmission admission, out ArenaMatch match, out int participant)
    {
        if (Seats.TryGetValue((admission.CharacterId, admission.RoomId, admission.Generation), out var seat))
        {
            (match, participant) = seat;
            return true;
        }
        match = null!;
        participant = -1;
        return false;
    }

    internal static void Bind(long connectionId, ArenaMatch match) => ByConnection[connectionId] = match;

    internal static void OnConnectionClosed(long connectionId)
    {
        if (ByConnection.TryRemove(connectionId, out var match))
        {
            match.OnConnectionClosed(connectionId);
        }
    }

    internal static void Remove(ArenaMatch match)
    {
        foreach (var participant in match.Participants)
            Seats.TryRemove((participant.CharacterId, match.RoomId, match.Generation), out _);
    }
}

/// <summary>The shared state of one Arena battle: one clock, one Life per player, the K.O.s of both teams.</summary>
public sealed partial class ArenaMatch
{
    public const int KnockoutsToWin = 10;
    public static readonly TimeSpan ReviveDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ReviveProtection = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ConnectWindow = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);
    private const uint HeartbeatTicks = 870;

    private sealed class Seat(int participant, BattleSessionContext session)
    {
        public int Participant { get; } = participant;
        public BattleSessionContext Session { get; } = session;
        public BattleAdmission Admission { get; } = session.Admission!;
        public byte[] Token { get; } = session.LoginToken;
        public IPAddress Address { get; } = session.RemoteAddress;

        /// <summary>Under battleLocks lean: counts the seat's arrival and every write of Populated / Connected.</summary>
        public SeatRoster? Roster
        {
            get;
            init
            {
                field = value;
                if (value is not null) value.Version++;
            }
        }

        public bool Populated
        {
            get;
            set
            {
                field = value;
                if (Roster is { } roster) roster.Version++;
            }
        }

        public bool Connected
        {
            get;
            set
            {
                field = value;
                if (Roster is { } roster) roster.Version++;
            }
        } = true;
        public int Sequence { get; set; }
        public ushort? LastTick { get; set; }
        public ulong Ticks { get; set; }
        public ulong NextAcknowledge { get; set; } = HeartbeatTicks;
        public BattleMusouGauge? Musou { get; set; }
        public DateTimeOffset PopulatedAt { get; set; }
        public bool ObjectiveCleared { get; set; }
    }

    private readonly object _gate = new();
    private readonly Seat?[] _seats = new Seat?[ArenaBattleCodec.RoleCount];
    private readonly ushort[] _health = new ushort[ArenaBattleCodec.RoleCount];
    private readonly ushort[] _maximum = new ushort[ArenaBattleCodec.RoleCount];
    private readonly bool[] _down = new bool[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _reviveAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _protectedUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly int[] _knockouts = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _commanders = new int[ArenaBattleCodec.RoleCount];
    private readonly (int X, int Z)[] _positions = new (int X, int Z)[ArenaBattleCodec.RoleCount];
    private readonly ArenaNpcField _npcs;
    private readonly int[] _withdrawals = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _occupied = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _teamScore = new int[2];
    private readonly bool[] _gone = new bool[ArenaBattleCodec.RoleCount];
    private bool _forfeitPending;
    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset _registeredAt;
    private DateTimeOffset? _startedAt;
    private readonly HashSet<int> _gaveBoots = [];
    private ushort _windDummy;
    private DateTimeOffset _windDummyUntil, _windPulse;
    private void PracticeEffects(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (Rules.Mode != ArenaBattleCodec.ArenaMode || Rules.Map != 13) return;
        foreach (var seat in PopulatedSeats(-1))
        {
            int p = seat.Participant;
            if (_gaveBoots.Contains(p) || now - seat.PopulatedAt < TimeSpan.FromMilliseconds(650)) continue;
            var free = Array.IndexOf(_itemKind, (byte)0);
            if (free < 0) continue;
            _gaveBoots.Add(p);
            // Native boots add 900 ticks to the local timer per pickup.
            for (var j = 0; j < 2; j++)
            {
                var at = _positions[p];
                Queue(outbound, p, [CampaignBattleCodec.BuildItemSpawn(seat.Sequence, (byte)free, BootsKind,
                    (ushort)Math.Clamp(at.X * 10, 0, 7999), (ushort)Math.Clamp(at.Z * 10, 0, 7999), false)]);
                Queue(outbound, p, [CampaignBattleCodec.BuildItemPickup(seat.Sequence, (byte)free, 0)]);
            }
            _speedUpUntil[p] = ExtendTimer(_speedUpUntil[p], now, TimeSpan.FromSeconds(30));
            ConsoleLog.Info($"Cursed Mountain p{p} opening boots delivered");
        }
        if (_windDummy == 0 || now < _windPulse) return;
        if (!_npcs.RolesOf(688).Contains(_windDummy)) { _windDummy = 0; return; }
        var active = now < _windDummyUntil;
        foreach (var seat in PopulatedSeats(-1))
            if (SeatShows(seat.Participant, _windDummy, 688, out var local))
                Queue(outbound, seat.Participant, ArenaBattleCodec.Status(new ArenaBattleCodec.Events(),
                    (byte)local, active ? SlowFlag : 0u));
        _windPulse = now.AddMilliseconds(100);
        if (!active) _windDummy = 0;
    }
    private int _hitTrace;
    private int _npcTrace;
    private IArenaRecordRepository? _records;
    private GameReturnRegistry? _returns;
    private CancellationTokenSource? _loop;

    public ArenaMatch(int roomId, long generation, byte tier, IReadOnlyList<ArenaParticipant> participants,
        IReadOnlyList<Game.CampaignMeleeObject> objects, Func<ushort, ushort> lifeOfWeapon, Func<DateTimeOffset>? clock = null,
        ArenaRules? rules = null, Guid? id = null)
        : this(ViewsWorld.Begin(rules, participants), roomId, generation, tier, participants, objects, lifeOfWeapon, clock, rules, id)
    {
    }

    private ArenaMatch(ViewsWorld world, int roomId, long generation, byte tier, IReadOnlyList<ArenaParticipant> participants,
        IReadOnlyList<Game.CampaignMeleeObject> objects, Func<ushort, ushort> lifeOfWeapon, Func<DateTimeOffset>? clock,
        ArenaRules? rules, Guid? id)
    {
        ViewsPhase = world.End();
        // A match of the Battle process carries the town's id from its first line on (temper, lieutenants, base structures).
        if (id is { } town)
            Id = town;
        Rules = rules ?? ArenaRules.Arena;
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(lifeOfWeapon);
        if (participants.Count is 0 or > ArenaBattleCodec.MaximumParticipants ||
            participants.Select(item => item.Index).Distinct().Count() != participants.Count ||
            participants.Any(item => item.Index is < 0 or >= ArenaBattleCodec.RoleCount) || objects.Count != ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(participants));
        RoomId = roomId;
        Generation = generation;
        Tier = tier;
        Participants = participants.OrderBy(item => item.Index).ToArray();
        Objects = objects;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _views = SeatViews(_clock);
        foreach (var participant in Participants)
        {
            _maximum[participant.Index] = (ushort)Math.Clamp((int)lifeOfWeapon(participant.WeaponId), 1, 0x640);
            _health[participant.Index] = _maximum[participant.Index];
            _positions[participant.Index] = (participant.Spawn.X, participant.Spawn.Z);
        }
        SeedGearLife();
        SeedItemMaxima();
        if (WeatherOn) DecideWeather();
        SeedTemper();
        _npcs = new ArenaNpcField(GarrisonPlaceholders.Materialized(Rules.Sources), Rules.Bases, ViewsPhase);
        // The field's lines go to the authority buffer, written after the match lock is released.
        _npcs.Log = FieldLog;
        _npcs.NearHoldMode = Rules.Mode != ArenaBattleCodec.ArenaMode;
        _npcs.RespawnPlaces = RespawnHolders;
        if (_npcs.FieldRespawnRule != TroopRespawnTestingRule.Off) _npcs.NearHoldMode = true;
        _npcs.Returned = NoteReturnDue;
        _npcs.RoleDistance = RoleDistanceToPlayer;
        _npcs.SharePlayerIds = () => Participants.Where(item => !_gone[item.Index]).Select(item => item.Index).ToList();
        _npcs.ShareArena = Rules.Mode == ArenaBattleCodec.ArenaMode;
        _npcs.PlayerTeams = PlayerTeams;
        _npcs.UseViews(_views, ViewEngagedAt, ViewHandoverPending, ViewSeatDistance, PlayerPlaces, _engagedAt);
        PlanLieutenants();
        PlaceStructures();
        if (Rules.Layouts is { } layouts && layouts.TryGetObjects(Rules.Map, Rules.Variant, out var authored))
        {
            // Every object the client has taken so far: the authored rows and the garrisons built at the start.
            var used = new HashSet<ushort>(authored.Select(item => item.ObjectId));
            used.UnionWith(Rules.Sources.Select(source => source.ObjectId));
            var known = Rules.Sources.Where(source => source.Base >= 0).ToList();
            _npcs.GarrisonBuilder = (definition, owner) =>
            {
                IReadOnlyList<CampaignNpcSource> built = CampaignGarrisons.Rebuild(layouts, definition, owner, used, known);
                if (ArenaBattleCodec.IsStrongholdArena(Rules)) built = ArenaBattleCodec.WithOfficerGuards(built); else
                if (ArenaBattleCodec.HasOfficerLife(Rules))
                    built = ArenaBattleCodec.WithOfficerGuards(built);
                known.AddRange(built);
                return GarrisonPlaceholders.Materialized(built);
            };
        }
        CreatedHook?.Invoke(this);
    }

    public Guid Id { get; } = Guid.NewGuid();
    public ArenaRules Rules { get; }
    public int RoomId { get; }
    public long Generation { get; }
    public byte Tier { get; }
    public IReadOnlyList<ArenaParticipant> Participants { get; }
    public IReadOnlyList<Game.CampaignMeleeObject> Objects { get; }
    public ArenaOutcomeCode? Outcome { get; private set; }
    public int ScoreOf(int team) { lock (_gate) return _teamScore[team]; }
    public ushort HealthOf(int participant) { lock (_gate) return _health[participant]; }
    public bool IsDown(int participant) { lock (_gate) return _down[participant]; }
    public int OccupiedBy(int participant) { lock (_gate) return _occupied[participant]; }

    public IReadOnlyList<ushort> NpcRolesOf(ushort objectId) { lock (_gate) return _npcs.RolesOf(objectId); }

    public byte BaseOwnerOf(int baseIndex) { lock (_gate) return _npcs.OwnerOf(baseIndex); }

    public int KnockoutsOf(int participant) { lock (_gate) return _knockouts[participant]; }
    public int CommandersOf(int participant) { lock (_gate) return _commanders[participant]; }
    public int NpcGroups { get { lock (_gate) return _npcs.ActiveGroups; } }
    public ushort NpcHealthOf(ushort role) { lock (_gate) return _npcs.HealthOf(role); }

    /// <summary>The participant of an index: one array read (it is asked on every hit), built once from the fixed list.</summary>
    public ArenaParticipant? Find(int participant)
    {
        var byIndex = _byIndex ??= IndexParticipants();
        return participant >= 0 && participant < byIndex.Length ? byIndex[participant] : null;
    }

    private ArenaParticipant?[]? _byIndex;

    private ArenaParticipant?[] IndexParticipants()
    {
        var byIndex = new ArenaParticipant?[Math.Max(ArenaBattleCodec.RoleCount, Participants.Count == 0 ? 0 : Participants.Max(item => item.Index) + 1)];
        foreach (var item in Participants)
            if (item.Index >= 0)
                byIndex[item.Index] ??= item;
        return byIndex;
    }

    /// <summary>Takes the repository and the Results return used at the end (the first seat's processor supplies them).</summary>
    internal void UseServices(IGameRepository repository, GameReturnRegistry returns)
    {
        lock (_gate)
        {
            _records ??= repository as IArenaRecordRepository;
            _results ??= repository as IBattleResultRepository;
            _resultQueue ??= repository as IBattleResultGateway;
            _returns ??= returns;
        }
    }

    internal void Start()
    {
        _registeredAt = _clock();
        var loop = new CancellationTokenSource();
        _loop = loop;
        _ = Task.Run(async () =>
        {
            try
            {
                if (_stepsPerTick > 1) await RunStepClock(loop.Token); else
                while (!loop.IsCancellationRequested)
                {
                    await Task.Delay(TickInterval, loop.Token);
                    _remote?.Ticked();
                    ClockTick();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                _remote?.ClockEnded();
                ConsoleLog.Warning($"Arena match {Id}: clock stopped: {exception.Message}");
            }
        });
    }

    /// <summary>02:06 of a seat: binds the Battle connection to its participant.</summary>
    internal bool TryBind(int participant, BattleSessionContext session, IGameRepository repository, GameReturnRegistry returns)
    {
        UseServices(repository, returns);
        lock (_gate)
        {
            if (Outcome is not null || Find(participant) is null || _seats[participant] is { Connected: true } || _stand[participant])
                return false;
            var rebind = _seats[participant] is not null;
            _seats[participant] = new Seat(participant, session) { Roster = RosterForSeat };
            _gone[participant] = false;
            ForgetFillInSeat(participant);
            ForgetLieutenantSeat(participant);
            if (OwnerEventsBound) ForgetBound(participant);
            if (ViewsOn) ResetSeatView(participant, rebind);
            ForgetSpawnsOf(participant);
            ForgetArming(participant);
        }
        ArenaBattleRegistry.Bind(session.ConnectionId, this);
        return true;
    }

    internal void UseMusou(int participant, BattleMusouGauge? gauge)
    {
        lock (_gate)
            if (_seats[participant] is { } seat)
            {
                seat.Musou = gauge;
                SeedGearMusou(participant, gauge);
                SeedItemMusou(participant, gauge);
                SeedTemperMusou(participant, gauge);
            }
    }

    /// <summary>02:07 of a seat: every present player at its place, the seat's own role 0 authorized, event 43.</summary>
    internal IReadOnlyList<byte[]> Populate(int participant, int sequence)
    {
        var outbound = new Dictionary<long, List<byte[]>>();
        using var held = HoldLines();
        try
        {
            return PopulateLocked(participant, sequence, outbound);
        }
        finally
        {
            AfterGate("populate", outbound);
            held.Dispose();
            RecordFinishedMatch();
            Flush(outbound);
            SubmitFinishedMatch(outbound);
        }
    }

    private IReadOnlyList<byte[]> PopulateLocked(int participant, int sequence, Dictionary<long, List<byte[]>> outbound)
    {
        lock (_gate)
        {
            if (_seats[participant] is not { } seat || seat.Populated)
                return [];
            seat.Populated = true;
            // Under the seats' own views the seat's client holds the NPC roles this population's S2C 29 name.
            _views?[participant].Reset();
            seat.Sequence = sequence;
            _startedAt ??= _clock();
            if (Rules.Mode == ArenaBattleCodec.ArenaMode && Rules.Map == 13 && _openingBootsUntil is null)
                _openingBootsUntil = _startedAt.Value.AddSeconds(30);
            var spawns = new ArenaBattleCodec.Events();
            foreach (var other in Participants)
            {
                if (SpawnedRoleEvents && BindsOwnWhileDown(spawns, participant, other)) continue;
                if (_down[other.Index] || _gone[other.Index] && other.Index != participant && !_stand[other.Index]) continue;
                ArenaBattleCodec.Spawn(spawns, other.Index, other.Spawn, _health[other.Index],
                    ArenaBattleCodec.RoleOf(participant, other.Index));
                SawSpawn(participant, other.Index);
            }
            SpawnFillIns(spawns, participant);
            if (PlayerMapShared) PopulateMapPlaces(spawns, participant, _clock());
            for (var com = 0; com < ArenaBattleCodec.RoleCount; com++)
                if (_stand[com] && com != participant && _spawnSeen[participant * ArenaBattleCodec.RoleCount + com] &&
                    !_departedTold[participant * ArenaBattleCodec.RoleCount + com])
                {
                    _departedTold[participant * ArenaBattleCodec.RoleCount + com] = true;
                    Departed(spawns, com);
                }
            ArenaBattleCodec.Authorize(spawns, 0);
            // The clock the HUD draws, from the server's start of the battle (event 47).
            ArenaBattleCodec.SetClock(spawns, ClockTicks(_clock()));
            ArenaBattleCodec.Acknowledge(spawns);
            var packets = new List<byte[]> { spawns.Build(sequence) };
            if (PracticeAvailable) packets.Add(PracticeModeEvent().Build(sequence));
            var replayed = ReplayCaptures(participant, sequence, packets);
            if (replayed) HoldReplayedElements(sequence, packets);
            seat.PopulatedAt = _clock();
            // Under the seats' own views a seat is sent only the groups of its view (PopulateView).
            if (!ViewsOn)
            {
            if (_npcs.ActiveGroups == 0 && _npcs.Groups > 0)
            {
                var (_, first) = _npcs.Stream(_clock(), PlayerPlaces(), force: true);
                var firstRearms = _npcs.TakeRearms();
                NoteRespawns(_clock(), first);
                AssignOwners(first);
                if (OwnerEventsBound) BindOthers(participant, first);
                if (_npcs.MapShared) QueueMapStep(_npcs.TakeMapStep(firstRearms, first), outbound, participant, stale: true);
                foreach (var other in PopulatedSeats(participant))
                    Queue(outbound, other.Participant, [.. RearmPackets(other.Sequence, first, firstRearms),
                        .. Rendered(other.Participant, first).SelectMany(group => StreamedGroup(other.Sequence, group)),
                        .. Handovers(other.Participant, other.Sequence, first), CampaignBattleCodec.BuildSimulationActivation(other.Sequence)]);
            }
            ClaimNearGroups(participant, _npcs.Present(), outbound);
            if (_npcs.MapShared) packets.AddRange(MapLatePackets(sequence));
            packets.AddRange(LeaderlessGroups(participant, sequence));
            if (OwnerEventsBound) BindGroups(participant, _npcs.Present());
            foreach (var group in _npcs.Present())
                if (ViewOf(participant).Render(group) is { } shown)
                    packets.Add(CampaignBattleCodec.BuildNpcGroup(sequence, shown));
            packets.AddRange(Handovers(participant, sequence, _npcs.Present()));
            packets.AddRange(LateLieutenants(participant, sequence, outbound));
            packets.AddRange(LateNpcHealth(participant, sequence));
            }
            else packets.AddRange(PopulateView(participant, sequence, outbound));
            packets.AddRange(LateGauges(participant, sequence));
            if (SpawnedRoleEvents) packets.AddRange(OwedGauges(participant, sequence));
            packets.Add(ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(sequence));
            packets.AddRange(LateSceneState(sequence));
            if (MapObjectsBreak) OweMapFires(participant, _clock());
            if (_openingBootsUntil is { } end && _clock() < end)
                foreach (var runner in Participants)
                    packets.Add(ArenaBattleCodec.Status(new ArenaBattleCodec.Events(),
                        ArenaBattleCodec.RoleOf(participant, runner.Index),
                        StatusOf(runner.Index, _clock()) | (_guardOn[runner.Index] ? GuardFlag : 0)).Build(sequence));
            if (_npcs.ReservePool) packets.AddRange(LateTroopReserves(sequence));
            packets.AddRange(LateBaseMeters(sequence, replayed));
            packets.AddRange(LateFillIns(participant, sequence));
            var scores = new ArenaBattleCodec.Events();
            foreach (var other in Participants.Where(item => _knockouts[item.Index] > 0))
                ArenaBattleCodec.Knockouts(scores, other.Spawn.ObjectId, (ushort)_knockouts[other.Index]);
            if (scores.Count > 0) packets.Add(scores.Build(sequence));
            if (WeatherEvent) PopulateWeather(participant, sequence, packets);
            if (LuckRandom) LateLuck(participant);
            if (LieutenantBuffsOn || LieutenantArmorOn) packets.AddRange(LateBuffs(participant, sequence));
            FlushInGate(outbound, ledger: false);
            ConsoleLog.Info($"Arena match {Id}: participant {participant} placed {Participants.Count} player(s) and " +
                $"{_npcs.ActiveGroups} of {_npcs.Groups} NPC groups ({_npcs.ActiveRoles} roles, per player " +
                $"[{string.Join(", ", _npcs.RolesPerPlayer(PlayerPlaces()))}]) " +
                $"[{string.Join(", ", Participants.Select(item => $"p{item.Index} team {item.Team} {item.Name} role {ArenaBattleCodec.RoleOf(participant, item.Index)} object {item.Spawn.ObjectId} at {item.Spawn.X}/{item.Spawn.Z}"))}].");
            return packets;
        }
    }

    /// <summary>A class-65 report of a seat: relays its own motion, applies its hits, answers Musou.</summary>
    internal IReadOnlyList<byte[]> Report(int participant, uint sequence, ushort tick, ReadOnlySpan<byte> payload,
        IReadOnlyList<ClientWorldObservation> observations)
    {
        var responses = new List<byte[]>();
        var outbound = new Dictionary<long, List<byte[]>>();
        var arrival = _clock();
        var ledgerStart = LedgerStamp();
        if (!ArenaBattleCodec.TryReadEvents(payload, out var events))
        {
            NoteDroppedReport(participant, 1);
            return responses;
        }
        using var handOver = HandOverWhenDone(outbound);
        using var held = HoldLines();
        if (_containFaults)
            return ReportContained(participant, sequence, tick, payload, observations, events, responses, outbound, arrival,
                ledgerStart, held);
        lock (_gate)
        {
            if (!ReportLocked(participant, sequence, tick, payload, observations, events, responses, outbound, arrival, ledgerStart))
                return responses;
            FlushInGate(outbound, ledger: true);
        }
        AfterGate("report", outbound);
        held.Dispose();
        RecordFinishedMatch();
        if (!LedgerFlush(outbound)) Flush(outbound);
        SubmitFinishedMatch(outbound);
        return responses;
    }

    /// <summary>
    /// The report inside the match lock; false where the report ends without its records and flush (a seat that is not connected, a battle
    /// over, a seat not populated).
    /// </summary>
    private bool ReportLocked(int participant, uint sequence, ushort tick, ReadOnlySpan<byte> payload,
        IReadOnlyList<ClientWorldObservation> observations, List<ArenaBattleCodec.ClientEvent> events, List<byte[]> responses,
        Dictionary<long, List<byte[]>> outbound, DateTimeOffset arrival, long ledgerStart)
    {
        {
            LedgerLocked(participant, ledgerStart);
            if (_seats[participant] is not { Connected: true } seat)
                return false;
            HeardFrom(participant, arrival);
            seat.Sequence = unchecked((int)sequence);
            if (seat.LastTick is { } last)
                seat.Ticks += unchecked((ushort)(tick - last));
            else
                seat.Ticks = tick;
            seat.LastTick = tick;
            var own = new ArenaBattleCodec.Events();
            if (seat.Ticks >= seat.NextAcknowledge)
            {
                responses.Add(TutorialStageCodec.BuildHeartbeatAcknowledgement(seat.Sequence));
                seat.NextAcknowledge = seat.Ticks + HeartbeatTicks - seat.Ticks % HeartbeatTicks;
            }
            if (seat.Populated)
                ArmSeat(participant, seat);
            if (seat.Populated)
                MarkRolesReady(participant, seat);
            if (BurnOn && !ElementStatesOn && seat.Populated) MarkElementReady(participant, seat);
            if (ElementStatesOn && seat.Populated) MarkElementReady(participant, seat);
            if (_outcomeDeferred is not null && seat.Populated)
                TellDeferred(participant, seat);
            if (Outcome is not null || !seat.Populated)
                return false;
            if (TryHandleArenaExit(participant, payload, events, outbound))
            {
                LedgerBuilt(participant, ledgerStart);
                return true; // Still flush the end and settlement; do not process combat in this report
            }
            if (_views is not null && HeldReport(participant, payload, events, _clock()) is { } kept)
            {
                // Under the seats' own views an event that names an NPC role the reporter's client does not hold is left out.
                payload = kept;
                if (!ArenaBattleCodec.TryReadEvents(kept, out events) || !ClientWorldEventCodec.TryReadOrderedEvents(kept, out var read))
                    return false;
                observations = read;
            }
            ObservePacket(participant, sequence, payload, events, arrival);
            var relays = RelayMap();
            foreach (var item in events)
            {
                // A fallen player's own client plays its fall and reports it; a remote actor that is airborne when event 7 arrives does not
                // start a death motion and takes the relayed motions.
                if (item.Id is 10 or 11 or 12 && ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7) == 0)
                {
                    if (SpawnedRoleEvents) RelayOwnAction(participant, payload, item, relays); else
                    foreach (var other in SeatsExcept(participant))
                        ArenaBattleCodec.Relay(RelayTo(relays, other.Participant), item.Id,
                            ArenaBattleCodec.RoleOf(other.Participant, participant), payload, item.BodyOffset);
                }
            }
            SyncReport(participant, payload, events, relays, _clock());
            if (BurnOn) ObserveBurn(participant, payload, events, _clock(), outbound);
            if (WindSlowOn) NoteOwnElementStates(participant, payload, events);
            if (!WindSlowOn && ElementStatesOn) NoteOwnElementStates(participant, payload, events);
            ReleaseGoneCorpses(_clock(), outbound);
            if (_ltFlasks is not null) ReleaseLieutenantFlasks(_clock(), outbound);
            RelayTalk(participant, payload, events, outbound);
            ObserveGuard(participant, payload, events, outbound);
            ObserveLieutenantCall(participant, payload, events, own);
            ObserveGuardedHits(participant, payload, events, relays, own, outbound);
            foreach (var observation in observations)
            {
                if (observation.Kind == ClientWorldObservationKind.Action && observation.Action.Role == 0)
                {
                    _positions[participant] = (observation.Action.X / 50, observation.Action.Z / 50);
                    _placeReported[participant] = true;
                    if (PlayerMapShared) NoteMapAction(participant, observation.Action.X, observation.Action.Z);
                    if (BrokerOn) ObserveSwing(participant, observation.Action, _clock());
                    NoteStance(participant, observation.Action.Motion);
                    // A Musou that starts while the Imperial Seal runs is not drained for the Seal's remaining ticks.
                    if (seat.Musou is { Active: false } idle)
                        idle.DrainCredit = SealCredit(participant, _clock());
                    seat.Musou?.ObserveCharge(observation.Action, _clock());
                    if (SpiritMovesOn && seat.Musou is { } spiritGauge) spiritGauge.SpiritMotions = SpiritMotionsOf(participant);
                }
                else if (observation.Kind == ClientWorldObservationKind.Action && RoleIn(participant, observation.Action.Role) is var actor &&
                         ArenaNpcField.IsNpcRole(actor) && (!BrokerOn || DeciderOf(actor, participant) == participant))
                {
                    // Only the owner's copy is the NPC (another client's reports of a role it does not own are its own view).
                    ObserveNpc(actor, observation.Action.X, observation.Action.Z);
                    NoteNpcMotion(participant, actor, observation.Action, _clock());
                }
                switch (observation.Kind)
                {
                    case ClientWorldObservationKind.ItemPickup:
                        Pickup(participant, observation.ItemPickup, outbound);
                        continue;
                    case ClientWorldObservationKind.FlaskUpgrade:
                        FlaskUpgrade(participant, outbound);
                        continue;
                    case ClientWorldObservationKind.SceneHit:
                        SceneHit(participant, observation.SceneHit, outbound);
                        continue;
                    case ClientWorldObservationKind.Action when seat.Musou is { } spending && spending.ObserveAction(observation.Action):
                        ArenaBattleCodec.Musou(own, 0, spending.Value);
                        break;
                    case ClientWorldObservationKind.MusouRequest:
                        AnswerMusouRequest(participant, seat, own);
                        break;
                    case ClientWorldObservationKind.Combat:
                        _reportedHit = observation.HitDetail;
                        Hit(participant, HitIn(participant, observation.Combat), own, outbound);
                        _reportedHit = null;
                        _vorpal = null;
                        break;
                }
            }
            if (_npcs.MapShared) QueueMapDefeats(outbound);
            if (BurnShown) RelayBurnStates(participant, payload, events, relays, _clock()); else
            if (ElementStatesOn) RelayElementStates(participant, payload, events, relays, _clock());
            SendChangedGauges(participant, own, outbound);
            MirrorGauges(arrival, outbound);
            ClearReleasedInReport();
            ReleaseMusouHolds(participant, events, own);
            if (own.Count > 0) responses.Add(own.Build(seat.Sequence));
            if (PlayerMapShared) ShareMapPlaces(participant, relays, _clock());
            AddFlushPulls(participant, relays, arrival);
            foreach (var (other, relay) in relays)
                Queue(outbound, other, relay);
            LedgerBuilt(participant, ledgerStart);
        }
        return true;
    }

    /// <summary>What an NPC's hit takes from a player: a sixteenth of the player's Life.</summary>
    public const int NpcDamageDivisor = 16;

    /// <summary>What an NPC's hit takes from another NPC.</summary>
    public const ushort NpcOnNpcDamage = CampaignBattleRuntime.OfficerDamage;

    /// <summary>One reported hit (events 13/14/44: attacker and target roles in the reporter's client).</summary>
    private void Hit(int reporter, WorldHit combat, ArenaBattleCodec.Events own, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        var attackerNpc = ArenaNpcField.IsNpcRole(combat.AttackerId);
        var targetNpc = ArenaNpcField.IsNpcRole(combat.TargetId);
        if (PracticeMap)
        {
            var fromPractice = attackerNpc && _npcs.SourceOfRole(combat.AttackerId) is { Prototype: 104, Team: 2 };
            var intoPractice = targetNpc && _npcs.SourceOfRole(combat.TargetId) is { Prototype: 104, Team: 2 };
            if (fromPractice && (!_practiceFighting || targetNpc) || intoPractice && attackerNpc)
                return;
        }
        if (NoteFillInHit(reporter, combat, attackerNpc, targetNpc))
        {
            FillInCombatHit(reporter, combat, attackerNpc, targetNpc, now, outbound);
            return;
        }
        if (LieutenantHit(reporter, combat, own, now, outbound)) return;
        if (!attackerNpc && combat.AttackerId >= ArenaBattleCodec.RoleCount ||
            !targetNpc && combat.TargetId >= ArenaBattleCodec.RoleCount)
            return;
        if (attackerNpc && targetNpc)
            NpcHitsNpc(reporter, combat, now, outbound);
        else if (targetNpc)
            PlayerHitsNpc(reporter, combat, own, now, outbound);
        else if (attackerNpc)
            NpcHitsPlayer(reporter, combat, now, outbound);
        else
            PlayerHitsPlayer(reporter, combat, own, now, outbound);
    }

    private void PlayerHitsPlayer(int reporter, WorldHit combat, ArenaBattleCodec.Events own, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        var attacker = ArenaBattleCodec.ParticipantOf(reporter, combat.AttackerWire);
        var target = ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        var attackerSide = attacker == reporter;
        var victimSide = target == reporter;
        if (attackerSide && Find(attacker) is { } aiming && Find(target) is { } aimed && aimed.Team != aiming.Team &&
            !_down[target] && _health[target] > 0)
            AimAt(reporter, combat.TargetWire, own);
        if (FriendlyBombsOn && FriendlyBomb(reporter, combat, attacker, target, victimSide, now, outbound)) return;
        string refusal = "";
        if (!attackerSide && !victimSide) refusal = "neither actor is the reporter's";
        else if (Find(attacker) is not { } striker || Find(target) is not { } struck) refusal = "no such participant";
        else if (striker.Team == struck.Team) refusal = "same team";
        else if (_down[attacker] || _down[target] || _health[target] == 0) refusal = "a fallen player";
        else if (now < _protectedUntil[target]) refusal = "just revived";
        else if (!victimSide && !(attackerSide && _stand[target])) refusal = "the target's own client reports the hits it takes";
        if (HitAuditOn) NotePvpHitAudit(reporter, attacker, target, refusal, now);
        if (refusal.Length != 0)
        {
            if (HitTraced) Trace($"hit event {combat.EventId} from p{reporter} (roles {combat.AttackerId} -> {combat.TargetId}: p{attacker} -> " +
                $"p{target}) ignored: {refusal}");
            return;
        }
        var lifeBefore = _health[target];
        var fell = DamagePlayer(target, DamageToPlayer(attacker, target), outbound);
        if (_leech == LeechTestingRule.Shown) LeechShown(attacker, lifeBefore - _health[target], outbound); else
        if (_leech == LeechTestingRule.Retail) LeechRetail(attacker, lifeBefore - _health[target], outbound); else
        LeechHeal(attacker, lifeBefore - _health[target], outbound);
        if (fell)
            BroadcastLastAttacker(target, Find(target)!.Spawn.ObjectId, Find(attacker)!.Spawn.ObjectId, outbound);
        else
            GainMusouTaken(target, attacker, lifeBefore - _health[target], own);
        GainMusou(attacker, reporter, own, outbound);
        DrainForVorpal(attacker, target, fell, outbound);
        DrainGuardDrain(attacker, target, fell, outbound);
        if (WindSlowOn) SlowForWind(attacker, target, fell, victimSide, now, outbound);
        if (_hitTrace++ < 200 || fell)
            ConsoleLog.Info($"Arena match {Id}: p{attacker} hit p{target} (event {combat.EventId}, reported by " +
                $"{(attackerSide ? "the attacker" : "the target")}): Life {_health[target]}/{_maximum[target]}{(fell ? ", defeated" : "")}.");
        if (fell)
            PlayerDown(target, attacker, outbound);
    }

    private void PlayerHitsNpc(int reporter, WorldHit combat, ArenaBattleCodec.Events own, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        var attacker = ArenaBattleCodec.ParticipantOf(reporter, combat.AttackerWire);
        var role = combat.TargetId;
        var team = _npcs.TeamOf(role);
        if (attacker == reporter && Find(reporter) is { } aiming && team >= 0 && team != aiming.Team && _npcs.HealthOf(role) > 0 &&
            SeatShows(reporter, role, out var aimed))
            AimAt(reporter, aimed, own, role);
        var decider = DeciderOf(role, reporter) is >= 0 and var owner ? owner : attacker;
        if (HitAuditOn) NoteNpcHitAudit(reporter, attacker, decider, team);
        if (reporter != decider || Find(attacker) is not { } striker || _down[attacker] || team < 0 || team == striker.Team)
        {
            if (HitTraced) Trace($"hit event {combat.EventId} from p{reporter} on NPC role {role} (team {team}) ignored");
            return;
        }
        NoteEngagement(role, attacker, now);
        NoteActive(role, attacker, Activity.Decided, now);
        var leechRetailBefore = _leech == LeechTestingRule.Retail ? ShownForLeech(role, _npcs.HealthOf(role)) : 0;
        var npcLifeBefore = _npcs.HealthOf(role);
        var leechShownBefore = _leech == LeechTestingRule.Shown ? ShownForLeech(role, npcLifeBefore) : 0;
        if (!_npcs.TryDamage(role, DamageToNpc(attacker, role), now, striker.Team, out var remaining, out var fell, out var capture,
                out var fallen, out var meter))
            return;
        if (_leech == LeechTestingRule.Shown) LeechShown(attacker, leechShownBefore - (fell ? 0 : ShownForLeech(role, remaining)), outbound); else
        if (_leech == LeechTestingRule.Retail) LeechRetail(attacker, leechRetailBefore - (fell ? 0 : ShownForLeech(role, remaining)), outbound); else
        LeechHeal(attacker, npcLifeBefore - remaining, outbound);
        NotePhase(PhasePlayerOnNpc, now);
        if (meter is { } moved)
            BroadcastMeter(moved, outbound);
        if (fallen is not null)
            Drop(fallen, role, now, outbound);
        if (fallen is not null)
            HealForNamedFall(attacker, fallen, outbound);
        if (capture is not null)
        {
            _occupied[attacker]++;
            BroadcastCapture(capture, striker.Spawn.ObjectId, $"p{attacker} ({striker.Name})", outbound);
        }
        if (BurnOn) BurnFromHit(reporter, attacker, role, fell, now, outbound);
        if (Rules.Map == 13 && PracticeAvailable && !fell && _reportedHit is { } elemental &&
            (elemental.Flags & ElementHitFlag) != 0 && _npcs.RolesOf(688).Contains(role) &&
            ElementOf(attacker, elemental, describe: false).Element == WindElement)
        {
            _windDummy = role;
            _windDummyUntil = now + WindSlowSpan;
            _windPulse = now;
        }
        BroadcastNpc(role, remaining, fell, outbound);
        GainMusou(attacker, reporter, own, outbound);
        DrainForVorpal(attacker, -1, fell, outbound);
        if (!fell) return;
        _knockouts[attacker]++;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Knockouts(new ArenaBattleCodec.Events(),
                Find(attacker)!.Spawn.ObjectId, (ushort)Math.Min(_knockouts[attacker], (1 << 14) - 1)));
        AnnounceKnockouts(attacker, outbound);
    }

    private void NpcHitsPlayer(int reporter, WorldHit combat, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var target = ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        var team = _npcs.TeamOf(combat.AttackerId);
        if (target != reporter || Find(target) is not { } struck || team < 0 || team == struck.Team || _down[target] ||
            _health[target] == 0 || now < _protectedUntil[target])
            return;
        _npcs.Engage(combat.AttackerId, now);
        NotePhase(PhaseNpcOnPlayer, now);
        NoteEngagement(combat.AttackerId, target, now);
        var lifeBefore = _health[target];
        if (NpcHitRetail) MarkNpcHit(target, combat.AttackerId);
        if (_npcStats == NpcStatsTestingRule.Retail) PrepareNpcStatsHit(target, combat.AttackerId);
        var fell = DamagePlayer(target, Scaled(-1, target, NpcHitOn(target)), outbound);
        if (NpcHitTraceOn) TraceNpcHit(target, combat.AttackerId, fell);
        if (WindSlowOwnBase) SlowForNpcWind(combat.AttackerId, team, target, fell, now, outbound);
        if (!fell)
        {
            var gained = new ArenaBattleCodec.Events();
            GainMusouTaken(target, -1, lifeBefore - _health[target], gained);
            if (gained.Count > 0)
                Queue(outbound, target, gained);
        }
        if (fell)
        {
            if (CreditNpcFall(target, struck, team, combat.AttackerId, outbound)) return;
            BroadcastLastAttacker(target, struck.Spawn.ObjectId, _npcs.ObjectOf(combat.AttackerId) ?? ArenaBattleCodec.NoAttacker, outbound);
            ConsoleLog.Info($"Arena match {Id}: p{target} fell to NPC role {combat.AttackerId} (team {team}).");
            PlayerDown(target, null, outbound);
        }
    }

    private void NpcHitsNpc(int reporter, WorldHit combat, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var host = PopulatedSeats(-1).Select(seat => seat.Participant).DefaultIfEmpty(-1).Min();
        var attackerTeam = _npcs.TeamOf(combat.AttackerId);
        var targetTeam = _npcs.TeamOf(combat.TargetId);
        var decider = DeciderOf(combat.TargetId, reporter) is >= 0 and var owner ? owner : host;
        if (reporter != decider || attackerTeam < 0 || targetTeam < 0 || attackerTeam == targetTeam)
            return;
        _npcs.Engage(combat.AttackerId, now);
        var capturer = _npcs.ObjectOf(combat.AttackerId);
        if (_npcs.TryDamage(combat.TargetId, NpcOnNpcDamage, now, attackerTeam, out var remaining, out var fell, out var capture, out _,
                out var meter))
        {
            if (meter is { } moved)
                BroadcastMeter(moved, outbound);
            if (BurnPathsOn) BurnFromNpcHit(reporter, combat, fell, now, outbound);
            BroadcastNpc(combat.TargetId, remaining, fell, outbound);
            if (capture is not null && capturer is { } capturingObject)
                BroadcastCapture(capture, capturingObject, $"NPC role {combat.AttackerId} (object {capturingObject})", outbound);
        }
    }

    /// <summary>Event 37 of the player's Life (event 7 when it falls) to every client, each in its own projection.</summary>
    private bool DamagePlayer(int target, ushort damage, Dictionary<long, List<byte[]>> outbound)
    {
        if (target == _npcStatsFor) damage = TakeNpcStatsHit();
        _health[target] = (ushort)Math.Max(0, _health[target] - damage);
        var fell = _health[target] == 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            var events = new ArenaBattleCodec.Events();
            ArenaBattleCodec.Health(events, ArenaBattleCodec.RoleOf(seat.Participant, target), _health[target]);
            if (fell) ArenaBattleCodec.Defeat(events, ArenaBattleCodec.RoleOf(seat.Participant, target));
            Queue(outbound, seat.Participant, events);
        }
        return fell;
    }

    /// <summary>A player is down: it withdraws and comes back later; a player's K.O. scores a commander for its team.</summary>
    private void PlayerDown(int target, int? attacker, Dictionary<long, List<byte[]>> outbound)
    {
        if (EndSettleOn && _creditFrozen) attacker = FrozenFall(target, attacker);
        _down[target] = true;
        if (ReviveRuleAdded) _reviveAt[target] = _clock() + FallWait; else
        _reviveAt[target] = _clock() + ReviveWait;
        _withdrawals[target]++;
        if (NpcHitTraceOn) TraceFall(target, attacker);
        _attackUpUntil[target] = default;
        _defenseUpUntil[target] = default;
        _sealUntil[target] = default;
        ClearFallenStates(target, outbound);
        ForgetEngagementOf(target);
        if (attacker is not { } killer || Find(killer) is not { } striker)
            return;
        _commanders[killer]++;
        _knockouts[killer]++;
        _teamScore[striker.Team]++;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Knockouts(new ArenaBattleCodec.Events(),
                striker.Spawn.ObjectId, (ushort)Math.Min(_knockouts[killer], (1 << 14) - 1)));
        ConsoleLog.Info($"Arena match {Id}: commander K.O. by p{killer} on p{target}; team 0 {_teamScore[0]} - team 1 {_teamScore[1]}.");
        AnnounceKnockouts(killer, outbound);
        if (EndSettleOn) SettleTenth(striker.Team, target); else
        if (_teamScore[striker.Team] >= KnockoutsToWin)
            Finish(striker.Team == 0 ? ArenaOutcomeCode.FirstTeamWins : ArenaOutcomeCode.SecondTeamWins, outbound, "ten commander K.O.s");
    }

    /// <summary>
    /// A base fell: event 6 (base, new owner, the capturing object) and event 33 for the old garrison's roles, to every client.
    /// </summary>
    private void BroadcastCapture(ArenaNpcField.BaseCapture capture, ushort capturer, string who, Dictionary<long, List<byte[]>> outbound)
    {
        PrepareCapture(capture, capturer);
        ForgetReturns(capture);
        RecordCapture(capture, capturer);
        if (ViewsOn) RetireDeadRecordsBeforeRebuild(capture.Garrison, outbound);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, [
                CampaignBattleCodec.BuildBaseState(seat.Sequence, capture.Index, capture.Owner, capturer, _urnsKept[capture.Index]),
                .. CaptureRetirePackets(seat.Participant, seat.Sequence, capture.Retired)]);
        HoldBaseElement(capture, outbound);
        NoteCaptureFalls(capture.Retired, _clock());
        NoteGarrisonRebuilt(capture.Garrison);
        AfterCapture(capture, capturer, outbound);
        SayCapturePhrase(capture, capturer, outbound);
        BreakKeptUrns(capture, capturer, outbound);
        ForgetTargets(capture.Retired, outbound);
        ForgetOwners(capture.Retired);
        ForgetPlaces(capture.Retired);
        ConsoleLog.Info($"Arena match {Id}: base {capture.Index} taken by {who}: owner {capture.Owner} " +
            $"(1 team 0, 2 team 1), {capture.Retired.Count} garrison role(s) retired; the new garrison objects " +
            $"[{string.Join(", ", capture.Garrison)}] come with event 29 near a player.");
        if (HasMeleeObjective) AfterObjectiveCapture(capture, outbound);
    }

    private void BroadcastMeter(ArenaNpcField.MeterChange meter, Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.BaseMeter(new ArenaBattleCodec.Events(), meter.Base, meter.Value));
    }

    public byte BaseMeterOf(int baseIndex) { lock (_gate) return _npcs.MeterOf(baseIndex); }

    /// <summary>
    /// Event 16 for a fallen player to every client: its killer's layout object (a player's or an NPC's), so the later withdrawal credits
    /// the right participant with the commander K.O.
    /// </summary>
    private void BroadcastLastAttacker(int target, ushort victimObject, ushort attackerObject, Dictionary<long, List<byte[]>> outbound)
    {
        if (EndSettleOn && _creditFrozen) attackerObject = FrozenAttacker(attackerObject);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.LastAttacker(new ArenaBattleCodec.Events(), victimObject, attackerObject));
        Trace($"p{target} (object {victimObject}) fell to object {attackerObject}; event 16 to every client");
    }

    /// <summary>Event 37 (and 7) of an NPC id to every client, each by its own role for it (<see cref="SeatView.TryLocal"/>).</summary>
    private void BroadcastNpc(ushort role, ushort remaining, bool fell, Dictionary<long, List<byte[]>> outbound,
        ushort fallenObject = NoObject)
    {
        var objectId = !ViewsOn ? NoObject : fallenObject != NoObject ? fallenObject : _npcs.FallenObjectOf(role) ?? NoObject;
        byte saw = 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            if (!SeatShows(seat.Participant, role, objectId, out var local)) continue;
            var events = ArenaBattleCodec.Health(new ArenaBattleCodec.Events(), local, ShownLife(role, remaining));
            if (fell) ArenaBattleCodec.Defeat(events, local);
            if (fell && ViewsOn) NoteDeadRecord(seat.Participant, role, local, objectId);
            Queue(outbound, seat.Participant, events);
            saw |= (byte)(1 << seat.Participant);
        }
        if (fell && ViewsOn) NoteObjectFall(objectId, saw);
    }

    private void GainMusou(int attacker, int reporter, ArenaBattleCodec.Events own, Dictionary<long, List<byte[]>> outbound)
    {
        if (_seats[attacker] is not { Musou: { } gauge } attackerSeat || !GainMusouForHit(attacker, gauge))
            return;
        if (attacker == reporter) ArenaBattleCodec.Musou(own, 0, gauge.Value);
        else if (SpawnedRoleEvents) QueueGauge(outbound, attackerSeat.Participant, attackerSeat.Participant, gauge.Value);
        else Queue(outbound, attackerSeat.Participant, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
    }

    /// <summary>NPC streaming around every present player (event 33 retires, event 29 then 43 materializes, to every client).</summary>
    private void StreamNpcs(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        // The melee condition goes into the Conditions line once, 5 s after a client's population (the HUD exists).
        foreach (var seat in PopulatedSeats(-1).Where(seat => !seat.ObjectiveCleared &&
            now - seat.PopulatedAt >= CampaignBattleRuntime.ObjectiveDisplay))
        {
            seat.ObjectiveCleared = true;
            if (HasMeleeObjective) QueueObjectiveLines(seat.Participant, outbound); else
            Queue(outbound, seat.Participant,
                ArenaBattleCodec.ConditionsLine(new ArenaBattleCodec.Events(), ArenaBattleCodec.ConfrontConditions));
            if (HasMeleeObjective) LogObjectiveLines(seat.Participant); else
            ConsoleLog.Info($"Arena match {Id}: p{seat.Participant} Conditions line: event 22 command 67 (table 33 " +
                $"#{ArenaBattleCodec.ConfrontConditions} \"Defeat 10 enemy officers!\").");
        }
        if (ViewsOn) { StreamSeatViews(now, outbound); return; }
        if (_npcs.Groups == 0) return;
        var (retired, spawned) = _npcs.Stream(now, PlayerPlaces());
        spawned = WithoutGhosts(spawned);
        var rearms = _npcs.TakeRearms();
        NoteRespawns(now, spawned);
        var mapStep = _npcs.MapShared ? _npcs.TakeMapStep(rearms, spawned) : null;
        if (mapStep is { Empty: false } && retired.Count == 0 && spawned.Count == 0) QueueMapStep(mapStep, outbound, -1, stale: false);
        if (retired.Count == 0 && spawned.Count == 0) return;
        ReleaseReusedRoles(spawned, now, outbound);
        ForgetOwners(retired);
        ForgetPlaces(retired);
        ForgetTargets(retired, outbound);
        // A role freed by a death is taken by the next group: the panels that still show it drop it first.
        ForgetTargets(spawned.SelectMany(RolesOf).ToHashSet(), outbound);
        AssignOwners(spawned);
        foreach (var seat in PopulatedSeats(-1))
        {
            var packets = RetirePackets(seat.Participant, seat.Sequence, retired);
            foreach (var group in Rendered(seat.Participant, spawned))
            {
                // A returned formation is re-armed (event 15) before its event 29, so its captain is a captain again.
                if (rearms.Contains(group.Object.ObjectId))
                {
                    var rearm = new ArenaBattleCodec.Events();
                    // A Troops base squad draws its members from the base's reserve: keep it full first.
                    if (_npcs.TroopsBaseOf(group.Object.ObjectId) is >= 0 and var troopsBase)
                        if (_npcs.ReservePool) ArenaBattleCodec.TroopReserve(rearm, (byte)troopsBase, _npcs.TroopReserveFor(group.Object.ObjectId)); else
                        ArenaBattleCodec.TroopReserve(rearm, (byte)troopsBase, ArenaBattleCodec.TroopBaseReserve);
                    packets.Add(ArenaBattleCodec.Rearm(rearm, group.Object.ObjectId).Build(seat.Sequence));
                }
                if (OwnerEventsBound) BindGroup(seat.Participant, group);
                packets.AddRange(StreamedGroup(seat.Sequence, group));
            }
            if (mapStep is not null) packets.AddRange(MapPackets(seat.Participant, seat.Sequence, mapStep, stale: false));
            packets.AddRange(Handovers(seat.Participant, seat.Sequence, spawned));
            if (spawned.Count > 0)
                packets.Add(CampaignBattleCodec.BuildSimulationActivation(seat.Sequence));
            Queue(outbound, seat.Participant, packets);
        }
        if (_npcTrace++ < 100)
            ConsoleLog.Info($"Arena match {Id}: NPC streaming, {retired.Count} role(s) retired, {spawned.Count} group(s) came; " +
                $"{_npcs.ActiveGroups} of {_npcs.Groups} groups ({_npcs.ActiveRoles} roles) near the players; roles per player " +
                $"[{string.Join(", ", _npcs.RolesPerPlayer(PlayerPlaces()))}].");
    }

    /// <summary>The authored places of the players who are in the battle (from their own reports).</summary>
    private List<(int X, int Z)> PlayerPlaces() =>
        Participants.Where(item => !_gone[item.Index]).Select(item => _positions[item.Index]).ToList();

    /// <summary>A hit trace line is still written (its string is built only then).</summary>
    private bool HitTraced => _hitTrace < 200;

    private void Trace(string message)
    {
        if (_hitTrace++ < 200)
            ConsoleLog.Info($"Arena match {Id}: {message}.");
    }

    internal void OnConnectionClosed(long connectionId)
    {
        var outbound = new Dictionary<long, List<byte[]>>();
        using var handOver = HandOverWhenDone(outbound);
        using var held = HoldLines();
        if (_containFaults)
        {
            LeaveContained(connectionId, outbound, held);
            return;
        }
        lock (_gate)
        {
            if (!LeaveLocked(connectionId, outbound))
                return;
            FlushInGate(outbound, ledger: false);
        }
        AfterGate("leave", outbound);
        held.Dispose();
        RecordFinishedMatch();
        Flush(outbound);
        SubmitFinishedMatch(outbound);
    }

    /// <summary>
    /// The leave inside the match lock; false where it ends without its records and flush (no such seat, or the battle is over).
    /// </summary>
    private bool LeaveLocked(long connectionId, Dictionary<long, List<byte[]>> outbound)
    {
        var seat = _seats.FirstOrDefault(item => item?.Session.ConnectionId == connectionId);
        if (seat is null || !seat.Connected) return false;
        seat.Connected = false;
        ForgetArming(seat.Participant);
        if (Outcome is not null) return false;
        _gone[seat.Participant] = true;
        ConsoleLog.Info($"Arena match {Id}: participant {seat.Participant} left the battle.");
        // The last human's guard, lieutenant and NPC roles are handed over first, as on every leave; the Arena exit cleanup
        // (TryCloseEmptyArena) then runs at the head of CheckForfeit.
        EndGuard(seat.Participant, "left", outbound);
        RetireLieutenantOf(seat.Participant, outbound);
        ReassignOwnedBy(seat.Participant, outbound);
        BecomeCom(seat.Participant, outbound);
        CheckForfeit(outbound);
        LeaveFillIns(seat.Participant, outbound);
        return true;
    }

    /// <summary>The clock: revivals, a team that is gone, the time limit.</summary>
    internal void Tick()
    {
        var outbound = new Dictionary<long, List<byte[]>>();
        var stop = false;
        string[] lines;
        using var handOver = HandOverWhenDone(outbound);
        using var held = HoldLines();
        if (_containFaults)
        {
            TickContained(outbound, held);
            return;
        }
        lock (_gate)
        {
            lines = TickLocked(outbound, ref stop);
            FlushInGate(outbound, ledger: false);
        }
        AfterGate("tick", outbound);
        held.Dispose();
        RecordFinishedMatch();
        Flush(outbound);
        SubmitFinishedMatch(outbound);
        WriteAuthorityLines(lines);
        if (stop) Stop();
    }

    /// <summary>
    /// The tick inside the match lock: sets <paramref name="stop"/> once the battle is over; returns the authority lines.
    /// </summary>
    private string[] TickLocked(Dictionary<long, List<byte[]>> outbound, ref bool stop)
    {
        if (_quickStep) return QuickTickLocked(outbound);
        {
            var now = _clock();
            if (Outcome is null && now - _registeredAt > ConnectWindow &&
                Participants.Any(item => _seats[item.Index] is null && !_gone[item.Index]))
            {
                foreach (var participant in Participants.Where(item => _seats[item.Index] is null && !_gone[item.Index]))
                {
                    _gone[participant.Index] = true;
                    ConsoleLog.Info($"Arena match {Id}: p{participant.Index} ({participant.Name}) never reached the battle.");
                }
                if (!_seats.Any(item => item is { Connected: true }))
                {
                    Outcome = ArenaOutcomeCode.Draw;
                    ConsoleLog.Warning($"Arena match {Id}: nobody reached the battle within {ConnectWindow.TotalSeconds:0} s; closed.");
                }
                else CheckForfeit(outbound);
            }
            if (Outcome is null && _forfeitPending && !_seats.Any(seat => seat is { Connected: true, Populated: false }))
                CheckForfeit(outbound);
            if (Outcome is not null)
            {
                if (_npcs.GarrisonStaysOpen) _npcs.EndGarrisonStays(now, "open");
                stop = true;
            }
            else if (_startedAt is not null)
            {
                ExpireItems(now);
                ReleaseHeldDrops(now, outbound);
                if (_ltFlasks is not null) ReleaseLieutenantFlasks(now, outbound);
                ClearCaptureFalls(now, outbound);
                if (MapObjectsBreak) MapFiresTick(now, outbound);
                StreamNpcs(now, outbound);
                SyncTick(now, outbound);
                SyncClocks(now, outbound);
                RecoverInBases(now, outbound);
                RegenerateItems(now, outbound);
                PracticeSealTick(now, outbound);
                PracticeEffects(now, outbound);
                ChargeMusou(now, outbound);
                GuardTick(now, outbound);
                AdvanceEffectsTick(now, outbound);
                if (WeatherTimed) WeatherTick(now, outbound);
                if (BurnOn) BurnTick(now, outbound);
                if (LifeTwiceTimer) LifeTwiceTick(now, outbound);
                MusouRegenTick(now, outbound);
                LieutenantTick(now, outbound);
                if (LieutenantBuffsOn || LieutenantArmorOn) LieutenantBuffTick(now, outbound);
                if (BurnShown) BurnStatesTick(now, outbound); else
                if (ElementStatesOn) ElementStatesTick(now, outbound);
                ReturnFallen(now, outbound);
                if (PlayerMapShared) MapPlacesTick(now, outbound);
                MirrorGauges(now, outbound);
                if (SpawnedRoleEvents) DeliverOwedGauges(outbound);
                if (HasMeleeObjective) ObjectiveTick(outbound);
                if (EndSettleOn) SettleAtLimit(now, outbound); else
                if (now - _startedAt.Value >= TimeSpan.FromSeconds(Rules.TimeLimitSeconds))
                    Finish(TimeLimitOutcome(), outbound, "time limit");
            }
            FillInTick(now, outbound);
            if (EndSettleOn) SettleDue(now, outbound);
            return TakeAuthorityLines();
        }
    }

    /// <summary>The fallen players whose wait is over come back: to themselves event 28, to the others 19 and 32.</summary>
    private void ReturnFallen(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var participant in Participants)
        {
            var index = participant.Index;
            if (!_down[index] || now < _reviveAt[index]) continue;
            _down[index] = false;
            if (ReviveRuleAdded) Revived(index, now);
            _health[index] = _maximum[index];
            _protectedUntil[index] = now + ReviveProtection;
            _seats[index]?.Musou?.Withdrawn(Rules.Mode != ArenaBattleCodec.ArenaMode);
            _target[index] = NoActorTarget;
            _sceneTarget[index] = NoSceneTarget;
            var (place, placeName) = RevivalPlace(participant);
            _positions[index] = (place.X, place.Z);
            if (PlayerMapShared) NoteMapReturn(index, place);
            foreach (var seat in PopulatedSeats(-1))
            {
                var events = new ArenaBattleCodec.Events();
                if (seat.Participant == index)
                {
                    ArenaBattleCodec.Revive(events, place);
                    ArenaBattleCodec.Target(events, NoActorTarget);
                    ArenaBattleCodec.SceneTarget(events, NoSceneTarget);
                }
                else
                {
                    // The other clients announce the withdrawal as the fallen player's own client does.
                    if (WithdrawnAtCorpse(index, seat)) { } else
                    ArenaBattleCodec.Withdraw(events, index);
                    ArenaBattleCodec.Spawn(events, index, place with { Heading = (byte)((place.Heading + 4) & 7) }, _health[index],
                        ArenaBattleCodec.RoleOf(seat.Participant, index));
                    SawSpawn(seat.Participant, index);
                    if (PlayerMapShared) ShareMapReturn(events, seat.Participant, index, now);
                }
                Queue(outbound, seat.Participant, events);
            }
            if (LuckRandom) LuckWithdrawn(index, outbound);
            ConsoleLog.Info($"Arena match {Id}: p{index} is back at {placeName}.");
            TellDeparted(outbound);
        }
    }

    /// <summary>
    /// Judgment Commander K.O.s at the time limit: the commander score decides (3/4); an equal score goes to the teams' K.O.s (14/15, the
    /// client first announces the equal score).
    /// </summary>
    private ArenaOutcomeCode TimeLimitOutcome()
    {
        if (ObjectiveTimeOut() is { } byObjective) return byObjective;
        if (JudgedTimeOut() is { } judged) return judged;
        if (_teamScore[0] != _teamScore[1])
            return _teamScore[0] > _teamScore[1] ? ArenaOutcomeCode.FirstTeamScore : ArenaOutcomeCode.SecondTeamScore;
        var knockouts = new int[2];
        foreach (var participant in Participants)
            knockouts[participant.Team] += _knockouts[participant.Index];
        return knockouts[0] > knockouts[1] ? ArenaOutcomeCode.FirstTeamJudged :
            knockouts[1] > knockouts[0] ? ArenaOutcomeCode.SecondTeamJudged : ArenaOutcomeCode.Draw;
    }

    private void CheckForfeit(Dictionary<long, List<byte[]>> outbound)
    {
        if (TryCloseEmptyArena()) return;
        if (EndSettleOn && SettleHoldsLeave()) return;
        var present = new bool[2];
        foreach (var participant in Participants)
            if (!_gone[participant.Index] || HoldsForCom(participant.Index)) present[participant.Team] = true;
        // testing.emptiedTeam forfeit: a team whose players have all left is not present (ArenaMatch.EmptiedTeam.cs).
        if (EmptiedTeamForfeits) DropEmptiedTeams(present);
        if (EmptySinceLaunch is not null) MirrorEmptyTeam(present);
        if (present[0] && present[1] || Outcome is not null) return;
        if (!present[0] && !present[1])
        {
            LogVorpalSummary();
            Outcome = ArenaOutcomeCode.Draw;
            ConsoleLog.Info($"Arena match {Id}: every player left; no result.");
            return;
        }
        // A seat that is still loading ignores 64:02, so the forfeit waits until every connected seat is in the battle.
        if (_seats.Any(seat => seat is { Connected: true, Populated: false }))
        {
            if (!_forfeitPending)
                ConsoleLog.Info($"Arena match {Id}: the other team left; the result waits until every present player is in the battle.");
            _forfeitPending = true;
            return;
        }
        _forfeitPending = false;
        Finish(present[0] ? ArenaOutcomeCode.FirstTeamWins : ArenaOutcomeCode.SecondTeamWins, outbound, "the other team left");
    }

    private void Finish(ArenaOutcomeCode code, Dictionary<long, List<byte[]>> outbound, string reason)
    {
        if (ObjectiveKeepsPlaying(reason)) return;
        if (Outcome is not null) return;
        Outcome = code;
        if (_remote is not null) Volatile.Write(ref _remoteOutbound, outbound);
        if (!_containFaults)
        {
            FinishTold(code, outbound, reason);
            return;
        }
        try
        {
            FinishTold(code, outbound, reason);
        }
        catch (Exception exception) when (Containable(exception))
        {
            FinishMinimal(code, outbound, exception);
        }
    }

    /// <summary>The end of the battle once its outcome is set: the records, every seat's Results and 64:02, the settlement pair.</summary>
    private void FinishTold(ArenaOutcomeCode code, Dictionary<long, List<byte[]>> outbound, string reason)
    {
        LogVorpalSummary();
        LogMusouLedger();
        LogMirrorSummary();
        LogRoleEventsSummary();
        if (_stepsPerTick > 1) LogClockSteps();
        if (PlayerMapShared) NoteMapSummary();
        if (BurnOn) LogBurnSummary();
        if (BurnPathsOn) LogBurnPathsSummary();
        if (ElementStatesOn) LogElementStatesSummary();
        LogWindSlowSummary();
        LogWindSlowOwnBaseSummary();
        if (LuckRandom) LogLuckSummary();
        if (!_arenaExitWithoutReceipt) LogSupportHonor(code);
        if (HitAuditOn) PrepareHitAudit();
        LogGearEvasion();
        if (NpcHitTraceOn) PrepareNpcHitTrace();
        var elapsed = _startedAt is { } started ? _clock() - started : TimeSpan.Zero;
        var rows = Participants.Select(item => new ArenaResultRow(item.Team, item.AccountId, item.CharacterId, item.Name,
            _commanders[item.Index], _withdrawals[item.Index], ArenaEndHonor(code, item))
        {
            TotalKnockouts = _knockouts[item.Index],
            Occupied = _occupied[item.Index],
            Upgrades = _upgrades[item.Index],
            WeaponId = ResultsWeaponOf(item),
            ItemId = ResultsItemOf(item),
        }).ToArray();
        if (!_arenaExitWithoutReceipt)
        {
            var receipt = new ArenaMatchReceipt(Id, Rules.Mode, _clock(), (int)elapsed.TotalSeconds, (byte)code, _teamScore[0], _teamScore[1],
                Participants.Where(item => !_gone[item.Index] || _seats[item.Index] is not null).Select(item => new ArenaMatchParticipant(
                    item.AccountId, item.CharacterId, item.Team, IsWin(code, item.Team), IsLoss(code, item.Team),
                    _commanders[item.Index], _withdrawals[item.Index], HonorWithSupport(code, item))
                {
                    TotalKnockouts = _knockouts[item.Index],
                    Occupied = _occupied[item.Index],
                    Upgrades = _flasksUsed[item.Index],
                }).ToArray());
            // Written by RecordFinishedMatch once the match lock is released (ArenaMatch.Receipts.cs; under merged as one result,
            // ArenaMatch.BattleResults.cs).
            if (!PrepareBattleResult(receipt, outbound))
            {
                _receiptToRecord = receipt;
                _wearToRecord = WearEntriesOf(receipt);
            }
        }
        else if (_remote is not null)
        {
            // The split process also needs to arm the Results, but there is no durable result to send.
            _held = new HeldOutcome((byte)code);
        }
        if (!_arenaExitWithoutReceipt) SayEndPhrases(code, outbound);
        foreach (var participant in Participants)
        {
            var result = new ArenaBattleResult(Id, participant.AccountId, participant.CharacterId, participant.Team, code,
                _commanders[participant.Index], _withdrawals[participant.Index], ArenaEndHonor(code, participant), elapsed,
                participant.SourceScene, participant.SourceSpawn, rows)
            {
                Mode = Rules.Mode,
                Battlefield = Rules.Battlefield,
            };
            if (_seats[participant.Index] is not { Connected: true } seat)
                continue;
            if (_faultEnd && !seat.Populated)
            {
                // FaultContainment: a seat still loading gets its 64:02 at its first report in the battle (ArenaMatch.Faults.cs).
                Defer(participant.Index, result);
                continue;
            }
            if (HoldOutcome(seat, result))
            {
                _outcomeTold[participant.Index] = true;
                continue;
            }
            ArenaBattleResults.Arm(result);
            if (_returns?.TryArmResults(seat.Admission, seat.Token, seat.Address, TimeSpan.FromMinutes(1)) == true)
                Game.ArenaResultsPresence.Expect(result);
            else
                ConsoleLog.Warning($"Arena match {Id}: the Results return of p{participant.Index} could not be armed.");
            Queue(outbound, participant.Index, [ArenaBattleCodec.BuildOutcome((byte)code)]);
            _outcomeTold[participant.Index] = true;
        }
        if (_npcs.GarrisonStaysOpen) _npcs.EndGarrisonStays(_clock(), "open");
        ConsoleLog.Info($"{Rules.Name} match {Id} over ({reason}): 64:02 code {(byte)code}, team 0 {_teamScore[0]} - team 1 " +
            $"{_teamScore[1]}, elapsed {elapsed.TotalSeconds:0} s [{string.Join(", ", rows.Select(row => $"{row.Name} team {row.Team} commanders {row.Knockouts} K.O.s {row.TotalKnockouts} withdrawals {row.Withdrawals} honor {row.Honor}"))}].");
        if (OutcomeHeld) return;
        var connections = Participants.Where(item => _seats[item.Index] is { Connected: true } && !IsDeferred(item.Index))
            .Select(item => _seats[item.Index]!.Session.ConnectionId).ToArray();
        _settlementPlanned = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            foreach (var connection in connections)
                SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                    TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
        });
    }

    /// <summary>
    /// The clock stops; the seats stay registered for two minutes, so the late packets of a seat still reach this match and never the
    /// one-player battle handlers.
    /// </summary>
    private void Stop()
    {
        _loop?.Cancel();
        if (_remote is { } remote) { remote.Stopped(this); return; }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(2));
            ArenaBattleRegistry.Remove(this);
        });
    }

    private static bool IsWin(ArenaOutcomeCode code, int team) => code switch
    {
        ArenaOutcomeCode.FirstTeamWins or ArenaOutcomeCode.FirstTeamScore or ArenaOutcomeCode.FirstTeamJudged => team == 0,
        ArenaOutcomeCode.SecondTeamWins or ArenaOutcomeCode.SecondTeamScore or ArenaOutcomeCode.SecondTeamJudged => team == 1,
        _ => false,
    };

    private static bool IsLoss(ArenaOutcomeCode code, int team) => code != ArenaOutcomeCode.Draw && !IsWin(code, team);

    /// <summary>Honor: a win 3 in the Musou tier, 2 in the Novice tier; a loss or draw 1.</summary>
    private int HonorOf(ArenaOutcomeCode code, int team) => IsWin(code, team) ? (Tier == 2 ? 2 : 3) : 1;

    private IEnumerable<Seat> PopulatedSeats(int except) =>
        _seats.Where(seat => seat is { Populated: true, Connected: true } && seat.Participant != except).Select(seat => seat!);

    private void Queue(Dictionary<long, List<byte[]>> outbound, int participant, ArenaBattleCodec.Events events)
    {
        if (events.IsLean)
        {
            QueueLean(outbound, participant, events);
            return;
        }
        if (_npcs.HasMapDefeats) RideMapDefeat(participant, events);
        if (SpawnedRoleEvents && !LifeBoundFor(participant, events)) return;
        if (events.Count == 0 || _seats[participant] is not { Connected: true } seat) return;
        Queue(outbound, participant, [events.Build(seat.Sequence)]);
    }

    private void Queue(Dictionary<long, List<byte[]>> outbound, int participant, IReadOnlyList<byte[]> packets)
    {
        if (_seats[participant] is not { Connected: true } seat) return;
        if (HoldUntilArmed(seat, packets)) return;
        if (!outbound.TryGetValue(seat.Session.ConnectionId, out var list))
            outbound[seat.Session.ConnectionId] = list = [];
        list.AddRange(packets);
    }

    private static void Flush(Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var (connection, packets) in outbound)
            ArenaBattleChannel.TrySend(connection, packets);
    }
}
