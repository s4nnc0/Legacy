using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>One confirmed Campaign battle whose CreateSolo went to the Battle process.</summary>
internal sealed class SoloLaunch
{
    public const int Undecided = 0, Remote = 1, Local = 2, Cancelled = 3;

    private SoloCreatedMessage? _created;
    private string? _refusal;
    private int _decision;
    private long _decidedTick;

    public required Guid LaunchId { get; init; }

    /// <summary>The town's admission: account, character, room handle, the town's Game connection, the seeded generation.</summary>
    public required BattleAdmission Admission { get; init; }

    public required GameSessionContext Session { get; init; }
    public required CampaignRoomProtocol.Room Room { get; init; }
    public required CampaignBattlePlan Plan { get; init; }

    /// <summary>The 080A confirm (Environment.TickCount64).</summary>
    public required long StartedTick { get; init; }

    /// <summary>The CreateSolo's deadline: the Battle process builds nothing it reads later.</summary>
    public required long DeadlineTick { get; init; }

    public int CharacterId => Admission.CharacterId;

    public SoloCreatedMessage? Created => Volatile.Read(ref _created);

    public string? Refusal => Volatile.Read(ref _refusal);

    public int Decision => Volatile.Read(ref _decision);

    public long DecidedTick => Interlocked.Read(ref _decidedTick);

    private long _forgetAfterTick = long.MaxValue;

    /// <summary>A placed battle the town forgets when no SoloClosed came by then.</summary>
    public long ForgetAfterTick
    {
        get => Interlocked.Read(ref _forgetAfterTick);
        set => Interlocked.Exchange(ref _forgetAfterTick, value);
    }

    public bool TrySetCreated(SoloCreatedMessage created) => Interlocked.CompareExchange(ref _created, created, null) is null;

    /// <summary>The Battle process that answered is gone (a reconcile): the decision keeps the town's own lease.</summary>
    public void ClearCreated(SoloCreatedMessage created) => Interlocked.CompareExchange(ref _created, null, created);

    public void SetRefusal(string reason) => Interlocked.CompareExchange(ref _refusal, reason, null);

    public bool TryDecide(int decision, long now)
    {
        if (Interlocked.CompareExchange(ref _decision, decision, Undecided) != Undecided)
            return false;
        Interlocked.Exchange(ref _decidedTick, now);
        return true;
    }
}

/// <summary>
/// The town's half of the Campaign battles placed in the Battle process (<see cref="IGamePveLink"/>, every handler on the link's reader
/// thread) and the state it keeps for them.
/// </summary>
internal sealed partial class PveGameLink : IGamePveLink, IDisposable
{
    /// <summary>Given-up launches kept per character; at this many the expired ones go before the next is added.</summary>
    private const int GivenUpPrune = 1024;

    /// <summary>An undecided launch past its deadline by this much whose Game connection is gone is decided by the retire thread.</summary>
    private const int UndecidedGraceMs = 2000;

    /// <summary>A placed battle with no SoloClosed is forgotten this long after its time limit.</summary>
    private const int ForgetMarginSeconds = 600;

    private readonly LinkClient _client;
    private readonly GameConnectionRegistry _connections;
    private readonly GameReturnRegistry _returns;
    private readonly BattleHandoffRegistry _handoffs;
    private readonly Func<CampaignBattleEntry, CampaignRecordOutcome> _record;
    private readonly GameMatchLink? _matches;
    private readonly BattlePresentation _town;
    private readonly ConcurrentDictionary<Guid, SoloLaunch> _launches = new();
    private readonly ConcurrentDictionary<int, (Guid Launch, long Until)> _givenUp = new();
    private readonly LinkLineBudgets _lines = new(TimeSpan.FromSeconds(1));
    private long _seed;
    private long _late, _lost, _reconcileRevokes, _remote, _local, _cancelled, _forgotten, _unplaced, _afterFaults;
    private int _disposed;

    public PveGameLink(LinkClient client, PveGameSettings settings, GameConnectionRegistry connections, GameReturnRegistry returns,
        BattleHandoffRegistry handoffs, BattlePresentation town, Func<CampaignBattleEntry, CampaignRecordOutcome> record,
        GameMatchLink? matches, long seed)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _returns = returns ?? throw new ArgumentNullException(nameof(returns));
        _handoffs = handoffs ?? throw new ArgumentNullException(nameof(handoffs));
        _town = town ?? throw new ArgumentNullException(nameof(town));
        _record = record ?? throw new ArgumentNullException(nameof(record));
        _matches = matches;
        if (seed < LinkPveLimits.SeededGeneration)
            throw new ArgumentOutOfRangeException(nameof(seed), $"the seed is a Unix time in ms, at least {LinkPveLimits.SeededGeneration}");
        _seed = seed;
        Public = new BattlePresentation(town.Address, checked((ushort)settings.PublicPort));
        Placement = new PvePlacement(client, settings, () => Placed, () => InFlight);
        Routes = LinkPveRoutes.Install(client, this);
    }

    public PveGameSettings Settings { get; }

    public PvePlacement Placement { get; }

    /// <summary>The 6C01 of a battle placed in the Battle process: the town's advertised address, the public Battle port.</summary>
    public BattlePresentation Public { get; }

    public GameResultsProxy Proxies { get; } = new();

    internal GamePveRoutes Routes { get; }

    internal LinkClient Client => _client;

    /// <summary>The town's process epoch (the GameEpoch of its messages).</summary>
    public Guid Epoch => _client.Self.Epoch;

    /// <summary>Launches whose CreateSolo went out and whose decision is not made yet.</summary>
    public int InFlight => _launches.Count(pair => pair.Value.Decision == SoloLaunch.Undecided);

    /// <summary>Battles placed in the Battle process and not closed yet.</summary>
    public int Placed => _launches.Count(pair => pair.Value.Decision == SoloLaunch.Remote);

    public long DecidedRemote => Interlocked.Read(ref _remote);

    public long DecidedLocal => Interlocked.Read(ref _local);

    public long DecidedCancelled => Interlocked.Read(ref _cancelled);

    /// <summary>Confirms that went to the town because the CreateSolo could not be sent (no live link, out of bounds).</summary>
    public long Unplaced => Interlocked.Read(ref _unplaced);

    /// <summary>SoloCreated answers that came after their launch was decided.</summary>
    public long LateCreated => Interlocked.Read(ref _late);

    /// <summary>Placed battles the Battle process no longer had at a Welcome (it restarted).</summary>
    public long Lost => Interlocked.Read(ref _lost);

    /// <summary>SoloRevoke sent at a Welcome for battles this town did not place there.</summary>
    public long ReconcileRevokes => Interlocked.Read(ref _reconcileRevokes);

    /// <summary>Placed battles forgotten because no SoloClosed came.</summary>
    public long Forgotten => Interlocked.Read(ref _forgotten);

    /// <summary>Decisions whose follow-up (a line, a SoloRevoke) threw; each decision stands.</summary>
    public long AfterFaults => Interlocked.Read(ref _afterFaults);

    public bool IsKnown(Guid launch) => _launches.ContainsKey(launch);

    internal SoloLaunch? LaunchOf(Guid launch) => _launches.TryGetValue(launch, out var found) ? found : null;

    /// <summary>The clock of the retire thread's tick (Environment.TickCount64).</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action? SendingHook { get; set; }

    /// <summary>
    /// The 080A confirm of a Campaign room under battleProcessPve: separate, on the Game connection (its send gate held).
    /// </summary>
    internal bool TryLaunch(GameSessionContext session, Character character, CampaignRoomProtocol.Room room, CampaignBattlePlan plan,
        int sequence, int handle, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(room);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(repository);
        result = GameProtocolResult.None;
        if (Volatile.Read(ref _disposed) != 0 || Placement.Decide() is not null)
            return false;
        if (character.WeaponId == 0)
        {
            if (WithStarterWeapon(session, character, repository) is not { } armed)
                return false;
            character = armed;
        }
        var now = Environment.TickCount64;
        var generation = Interlocked.Increment(ref _seed);
        room.Generation = generation;
        room.Phase = CampaignRoomProtocol.Phase.LaunchScheduled;
        var admission = new BattleAdmission(session.AccountId, character.Id, handle, session.ConnectionId, generation);
        if (!_handoffs.TryArm(admission, session.LoginToken, session.RemoteAddress,
                TimeSpan.FromSeconds(PveGameSettings.HandoffSeconds)))
        {
            CampaignRoomProtocol.CancelLaunch(room);
            result = GameProtocolResult.One(CampaignRoomWireCodec.BuildNotReady(sequence, handle, -1));
            return true;
        }
        if (CampaignGearResist.On) CampaignGearResist.Attach(plan, CampaignGearResist.Freeze(character, repository));
        CampaignBattleRegistry.Register(admission, plan);
        var launch = new SoloLaunch
        {
            LaunchId = Guid.NewGuid(),
            Admission = admission,
            Session = session,
            Room = room,
            Plan = plan,
            StartedTick = now,
            DeadlineTick = now + PveGameSettings.CountdownMs - PveGameSettings.DecisionMarginMs,
        };
        var supersedes = SupersededBy(character.Id, launch.LaunchId, now);
        var message = new CreateSoloMessage(launch.LaunchId, LinkSoloKind.Campaign, Epoch, PersistenceGateway.CampaignProcess,
            LinkPveLimits.BattleKey(handle, generation),
            LinkPveMap.ToLease(admission, session.LoginToken, session.RemoteAddress, now + PveGameSettings.HandoffSeconds * 1000L),
            LinkMatchMap.ToLink(character), LinkPveMap.EquippedCopy(character), LinkPveMap.ToLink(plan), supersedes, launch.DeadlineTick);
        if (BattleGearColours.InBattle) message = BattleGearColours.WithColours(message, character);
        if (CampaignGearResist.On) message = CampaignGearResist.WithResist(message, plan);
        _launches[launch.LaunchId] = launch;
        string? problem = null;
        var sent = false;
        try
        {
            SendingHook?.Invoke();
            sent = LinkPveSend.CreateSolo(_client, message, out problem);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException or
                                              NotSupportedException or System.Text.Json.JsonException)
        {
            problem = LinkLines.Describe(exception);
        }
        if (!sent)
        {
            _launches.TryRemove(launch.LaunchId, out _);
            launch.TryDecide(SoloLaunch.Local, now);
            Interlocked.Increment(ref _unplaced);
            _lines.Warn("unplaced", $"Game[{session.ConnectionId}] Campaign room {handle}: battle {launch.LaunchId} starts in the town: " +
                (problem is null ? "no live link took its CreateSolo." : $"its CreateSolo is out of bounds ({problem})."));
            result = Answer(sequence, handle, GameOutboundFrame.Delayed(TimeSpan.FromSeconds(Game.FirstBattleWireCodec.LaunchDelaySeconds),
                    FirstBattleLobbyCodec.BuildEndpoint(_town), FirstBattleLobbyCodec.BuildStart())
                with
                {
                    CanSend = () => CampaignRoomProtocol.IsLaunchCurrent(session, room, generation),
                });
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {handle} ready: battle of Campaign {plan.Campaign} armed (map " +
            $"{plan.Map}, variant {plan.Variant}, Force {plan.OwnForce} vs {plan.EnemyForce}); CreateSolo {launch.LaunchId} sent to the " +
            $"Battle process (generation {generation}{(supersedes is { } earlier ? $", supersedes {earlier}" : "")}); 6C01/6D01 in " +
            $"{Game.FirstBattleWireCodec.LaunchDelaySeconds} s name port {Public.Port} if it is created by then, else port {_town.Port}.");
        var delay = TimeSpan.FromSeconds(Game.FirstBattleWireCodec.LaunchDelaySeconds);
        result = new GameProtocolResult([
            GameOutboundFrame.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true)),
            GameOutboundFrame.Delayed(delay, FirstBattleLobbyCodec.BuildEndpoint(Public), FirstBattleLobbyCodec.BuildStart())
            with
            {
                CanSend = () => Decide(launch) == SoloLaunch.Remote,
            },
            GameOutboundFrame.Delayed(delay, FirstBattleLobbyCodec.BuildEndpoint(_town), FirstBattleLobbyCodec.BuildStart())
            with
            {
                CanSend = () => Decide(launch) == SoloLaunch.Local && CampaignRoomProtocol.IsLaunchCurrent(session, room, generation),
            },
        ]);
        return true;
    }

    private static GameProtocolResult Answer(int sequence, int handle, GameOutboundFrame delayed) =>
        new([GameOutboundFrame.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true)), delayed]);

    /// <summary>
    /// The starter weapon the battle would give at its bootstrap (the Battle process has no storage): given here, in the town's storage,
    /// before the CreateSolo.
    /// </summary>
    private Character? WithStarterWeapon(GameSessionContext session, Character character, IGameRepository repository)
    {
        Character? armed;
        try
        {
            armed = repository.EnsureCharacterHasWeapon(session.AccountId, character.Id, CharacterDefaults.FirstBattleStarterWeaponCatalogId,
                CharacterDefaults.FirstBattleStarterWeaponCatalogRank);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or InvalidDataException or TimeoutException)
        {
            _lines.Warn("weapon", $"Game[{session.ConnectionId}]: the starter weapon of character {character.Id} could not be given " +
                $"({LinkLines.Describe(exception)}); the Campaign battle starts in the town.");
            return null;
        }
        if (armed is { WeaponId: not 0 })
            return armed;
        _lines.Warn("weapon", $"Game[{session.ConnectionId}]: character {character.Id} has no weapon after the starter weapon was given; " +
            "the Campaign battle starts in the town.");
        return null;
    }

    /// <summary>The earlier launch of this character the next CreateSolo names (Supersedes).</summary>
    private Guid? SupersededBy(int character, Guid launchId, long now)
    {
        SoloLaunch? earlier = null;
        foreach (var (_, launch) in _launches)
            if (launch.CharacterId == character && launch.LaunchId != launchId && launch.Decision == SoloLaunch.Undecided &&
                (earlier is null || launch.StartedTick > earlier.StartedTick))
                earlier = launch;
        if (earlier is not null && earlier.TryDecide(SoloLaunch.Cancelled, now))
        {
            Interlocked.Increment(ref _cancelled);
            Settle(earlier, SoloLaunch.Cancelled, LinkWords.Superseded, now);
            return earlier.LaunchId;
        }
        if (_givenUp.TryGetValue(character, out var given))
        {
            if (given.Until > now && given.Launch != launchId)
                return given.Launch;
            _givenUp.TryRemove(KeyValuePair.Create(character, given));
        }
        return null;
    }

    /// <summary>
    /// The one decision of a launch, made by the first of its two delayed 6C01 under the Game connection's send gate (or by the retire
    /// thread for a connection that is gone).
    /// </summary>
    internal int Decide(SoloLaunch launch) => Decide(launch, Environment.TickCount64);

    internal int Decide(SoloLaunch launch, long now)
    {
        var decided = launch.Decision;
        if (decided != SoloLaunch.Undecided)
            return decided;
        var current = CampaignRoomProtocol.IsLaunchCurrent(launch.Session, launch.Room, launch.Admission.Generation);
        var created = launch.Created;
        var late = IsPastLease(launch, now);
        var decision = !current ? SoloLaunch.Cancelled
            : !late && created is not null && created.BattleEpoch == _client.BattleEpoch ? SoloLaunch.Remote
            : SoloLaunch.Local;
        if (!launch.TryDecide(decision, now))
            return launch.Decision;
        switch (decision)
        {
            case SoloLaunch.Remote:
                Interlocked.Increment(ref _remote);
                break;
            case SoloLaunch.Local:
                Interlocked.Increment(ref _local);
                break;
            default:
                Interlocked.Increment(ref _cancelled);
                break;
        }
        Settle(launch, decision, decision == SoloLaunch.Cancelled ? LinkWords.Cancelled
            : launch.Refusal is null && (created is null || late) ? LinkWords.Timeout : LinkWords.Cancelled, now);
        return decision;
    }

    private static bool IsPastLease(SoloLaunch launch, long now) => now - launch.StartedTick > PveGameSettings.HandoffSeconds * 1000L;

    /// <summary><see cref="After"/> of a decision just made.</summary>
    private void Settle(SoloLaunch launch, int decision, string reason, long now)
    {
        try
        {
            After(launch, decision, reason, now);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _afterFaults);
            if (_lines.For("after-fault").Admit($"Game[{launch.Admission.SourceConnectionId}] Campaign room {launch.Admission.RoomId}: " +
                    $"battle {launch.LaunchId} is decided ({(decision == SoloLaunch.Remote ? "Battle process" : decision == SoloLaunch.Local ? "town" : "cancelled")}) " +
                    $"but its follow-up failed ({LinkLines.Describe(exception)}); the decision stands.") is { } line)
                LastChance.GuardedLine(error: true, line);
        }
    }

    /// <summary>What a decision changes.</summary>
    private void After(SoloLaunch launch, int decision, string reason, long now)
    {
        var admission = launch.Admission;
        var connection = admission.SourceConnectionId;
        var handle = admission.RoomId;
        switch (decision)
        {
            case SoloLaunch.Remote:
            {
                _handoffs.TryRevoke(admission.CharacterId, admission.Generation);
                CampaignBattleRegistry.Remove(admission);
                launch.ForgetAfterTick = now + (launch.Plan.TimeLimitSeconds + ForgetMarginSeconds) * 1000L;
                AddMember(launch, now + Settings.RetireCapSeconds * 1000L);
                ConsoleLog.Info($"Game[{connection}] Campaign room {handle}: battle {launch.LaunchId} goes to the Battle process (port " +
                    $"{Public.Port}, Battle epoch {launch.Created?.BattleEpoch:D}, generation {admission.Generation}; decided " +
                    $"{now - launch.StartedTick} ms after the confirm); the town's own lease and plan are dropped.");
                return;
            }
            case SoloLaunch.Local:
            {
                GiveUp(launch, now);
                _launches.TryRemove(launch.LaunchId, out _);
                Revoke(launch.LaunchId, reason);
                var why = launch.Refusal is { } refusal ? $"the Battle process refused it: {refusal}"
                    : IsPastLease(launch, now) ? $"decided {now - launch.StartedTick} ms after the confirm, past the Battle process's lease"
                    : launch.Created is not null ? "its SoloCreated came from a Battle process the link is no longer up with"
                    : "no SoloCreated by the end of the countdown";
                _lines.Warn("fallback", $"Game[{connection}] Campaign room {handle}: battle {launch.LaunchId} starts in the town ({why}); " +
                    $"6C01 names port {_town.Port} with the town's own lease.");
                return;
            }
            default:
            {
                GiveUp(launch, now);
                _launches.TryRemove(launch.LaunchId, out _);
                // The launch can never start now: its lease and plan go (a withdraw dropped them already; a closed connection did not).
                _handoffs.TryRevoke(admission.CharacterId, admission.Generation);
                CampaignBattleRegistry.Remove(admission);
                Revoke(launch.LaunchId, reason);
                if (_lines.For("cancelled").Admit($"Game[{connection}] Campaign room {handle}: battle {launch.LaunchId} is not started " +
                        $"({reason}); SoloRevoke sent to the Battle process.") is { } line)
                    ConsoleLog.Info(line);
                return;
            }
        }
    }

    private void GiveUp(SoloLaunch launch, long now)
    {
        if (_givenUp.Count >= GivenUpPrune)
            foreach (var (character, entry) in _givenUp)
                if (entry.Until <= now)
                    _givenUp.TryRemove(KeyValuePair.Create(character, entry));
        _givenUp[launch.CharacterId] = (launch.LaunchId, now + Settings.SupersedeMs);
    }

    private void Revoke(Guid launchId, string reason)
    {
        SendingHook?.Invoke();
        LinkPveSend.Revoke(_client, new SoloRevokeMessage(launchId, Epoch, reason), Settings.RevokeLife);
    }

    public void Created(SoloCreatedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_launches.TryGetValue(message.LaunchId, out var launch))
        {
            if (launch.Decision == SoloLaunch.Undecided)
            {
                launch.TrySetCreated(message);
                return;
            }
            if (launch.Decision == SoloLaunch.Remote)
                return;
        }
        Interlocked.Increment(ref _late);
        _lines.Warn("late-created", $"Battle link (town): SoloCreated for Campaign battle {message.LaunchId} came after its decision; " +
            "the battle is revoked.");
        Revoke(message.LaunchId, LinkWords.Cancelled);
    }

    public void Refused(RefusedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_launches.TryGetValue(message.Id, out var launch))
            launch.SetRefusal(message.Reason ?? LinkWords.Error);
    }

    /// <summary>The battle left the Battle process: its launch is forgotten.</summary>
    public void Closed(SoloClosedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var known = _launches.TryRemove(message.LaunchId, out var launch);
        var waiting = launch is not null && IsWaiting(launch);
        if (_lines.For("closed").Admit($"Battle link (town): Campaign battle {message.LaunchId} left the Battle process ({message.Reason}); " +
                (known ? $"room {launch!.Admission.RoomId} launch {launch.Admission.Generation} forgotten" +
                         (waiting ? "; its player keeps the 0xB cap." : ".") : "the town kept nothing of it.")) is { } line)
            ConsoleLog.Info(line);
    }

    /// <summary>
    /// After every Welcome, on the link's writer thread before its first frame: a solo battle of this town alive there that the town did
    /// not launch (or no longer keeps) is revoked.
    /// </summary>
    internal void Reconcile(Guid battleEpoch, IReadOnlyList<LiveEntry> live)
    {
        ArgumentNullException.ThrowIfNull(live);
        var listed = new HashSet<Guid>();
        var revoked = 0;
        foreach (var entry in live)
        {
            if (entry is null || entry.Kind != LinkPveWords.KindSolo)
                continue;
            listed.Add(entry.Id);
            if (entry.GameEpoch != Epoch || _launches.ContainsKey(entry.Id))
                continue;
            Revoke(entry.Id, LinkWords.Reconcile);
            revoked++;
        }
        var lost = new List<SoloLaunch>();
        foreach (var (id, launch) in _launches)
        {
            if (listed.Contains(id))
                continue;
            if (launch.Decision == SoloLaunch.Remote)
            {
                if (_launches.TryRemove(KeyValuePair.Create(id, launch)))
                    lost.Add(launch);
            }
            else if (launch.Decision == SoloLaunch.Undecided && launch.Created is { } created)
                launch.ClearCreated(created);
        }
        Interlocked.Add(ref _reconcileRevokes, revoked);
        Interlocked.Add(ref _lost, lost.Count);
        if (revoked > 0)
            ConsoleLog.Info($"Battle link (town): {revoked} Campaign battle(s) alive in the Battle process (epoch {battleEpoch:D}) were not " +
                "launched there by this town; revoked.");
        foreach (var launch in lost.Take(8))
            ConsoleLog.Warning($"Battle link (town): Campaign battle {launch.LaunchId} (room {launch.Admission.RoomId}) is lost with the " +
                $"Battle process (now {battleEpoch:D}); its launch is forgotten.");
        if (lost.Count > 8)
            ConsoleLog.Warning($"Battle link (town): {lost.Count - 8} more Campaign battle(s) lost with the Battle process.");
    }

    /// <summary>
    /// Once a second on the retire thread: the 0xB cap and the closed Game connections of the players waiting for their RetireSource.
    /// </summary>
    internal void Tick()
    {
        var now = Clock();
        TickMembers(now);
        foreach (var (id, launch) in _launches)
        {
            switch (launch.Decision)
            {
                case SoloLaunch.Undecided when now > launch.DeadlineTick + PveGameSettings.DecisionMarginMs + UndecidedGraceMs:
                    if (!IsCurrent(launch.Admission))
                    {
                        if (launch.TryDecide(SoloLaunch.Cancelled, now))
                        {
                            Interlocked.Increment(ref _cancelled);
                            Settle(launch, SoloLaunch.Cancelled, LinkPveWords.SourceClosed, now);
                        }
                    }
                    else if (now > launch.StartedTick + (PveGameSettings.HandoffSeconds + 5) * 1000L)
                        Decide(launch, now);
                    break;
                case SoloLaunch.Remote when now > launch.ForgetAfterTick:
                    // A player still waiting for its RetireSource keeps its 0xB cap.
                    if (!_launches.TryRemove(KeyValuePair.Create(id, launch)))
                        break;
                    Interlocked.Increment(ref _forgotten);
                    _lines.Warn("forgotten", $"Battle link (town): no SoloClosed for Campaign battle {id} within its time limit and " +
                        $"{ForgetMarginSeconds} s; the town forgets it.");
                    break;
            }
        }
        if (_givenUp.Count > 0)
            foreach (var (character, entry) in _givenUp)
                if (entry.Until <= now)
                    _givenUp.TryRemove(KeyValuePair.Create(character, entry));
    }

    /// <summary>Whether the Game connection of the admission is registered and its room's launch is still this one.</summary>
    private bool IsCurrent(BattleAdmission admission)
    {
        try
        {
            return _connections.IsCurrent(admission);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Proxies.Clear();
        _launches.Clear();
        _members.Clear();
        _givenUp.Clear();
    }
}
