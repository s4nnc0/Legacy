using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>Counts of the matches of the Battle process (read lock-free).</summary>
internal sealed class BattleMatchCounters
{
    private long _created, _refusedFull, _refusedLease, _revoked, _superseded, _retires, _sourceClosed, _finished, _armsOnly,
        _released, _settleCap, _durableCap, _returnCap, _returned, _closed, _seatsClosed, _stale, _timerFaults, _finishFaults;

    public long Created => Interlocked.Read(ref _created);
    public long RefusedFull => Interlocked.Read(ref _refusedFull);
    public long RefusedLease => Interlocked.Read(ref _refusedLease);
    public long Revoked => Interlocked.Read(ref _revoked);
    public long Superseded => Interlocked.Read(ref _superseded);
    public long Retires => Interlocked.Read(ref _retires);
    public long SourceClosed => Interlocked.Read(ref _sourceClosed);
    public long Finished => Interlocked.Read(ref _finished);
    public long ArmsOnly => Interlocked.Read(ref _armsOnly);

    /// <summary>Seats told 64:02 after the town's arming.</summary>
    public long Released => Interlocked.Read(ref _released);

    /// <summary>Matches whose seats were closed because the town did not arm their Results in time.</summary>
    public long SettleCap => Interlocked.Read(ref _settleCap);

    public long DurableCap => Interlocked.Read(ref _durableCap);

    /// <summary>Seats closed because their player had no Results login in time.</summary>
    public long ReturnCap => Interlocked.Read(ref _returnCap);

    /// <summary>ReturnedToGame that closed a seat.</summary>
    public long Returned => Interlocked.Read(ref _returned);

    public long Closed => Interlocked.Read(ref _closed);

    /// <summary>Battle connections the Battle process closed itself.</summary>
    public long SeatsClosed => Interlocked.Read(ref _seatsClosed);

    /// <summary>Answers or notes for a match, seat or Battle process this process does not know (late or of another epoch).</summary>
    public long Stale => Interlocked.Read(ref _stale);

    public long TimerFaults => Interlocked.Read(ref _timerFaults);

    /// <summary>Ends that could not be handed to the town (their MatchFinished never left; the seats closed without 64:02).</summary>
    public long FinishFaults => Interlocked.Read(ref _finishFaults);

    public void CountCreated() => Interlocked.Increment(ref _created);
    public void CountRefusedFull() => Interlocked.Increment(ref _refusedFull);
    public void CountRefusedLease() => Interlocked.Increment(ref _refusedLease);
    public void CountRevoked() => Interlocked.Increment(ref _revoked);
    public void CountSuperseded() => Interlocked.Increment(ref _superseded);
    public void CountRetire() => Interlocked.Increment(ref _retires);
    public void CountSourceClosed() => Interlocked.Increment(ref _sourceClosed);

    public void CountFinished(bool withResult)
    {
        Interlocked.Increment(ref _finished);
        if (!withResult)
            Interlocked.Increment(ref _armsOnly);
    }

    public void CountReleased(int seats) => Interlocked.Add(ref _released, seats);
    public void CountSettleCap() => Interlocked.Increment(ref _settleCap);
    public void CountDurableCap() => Interlocked.Increment(ref _durableCap);
    public void CountReturnCap(int seats) => Interlocked.Add(ref _returnCap, seats);
    public void CountReturned() => Interlocked.Increment(ref _returned);
    public void CountClosed() => Interlocked.Increment(ref _closed);
    public void CountSeatClosed() => Interlocked.Increment(ref _seatsClosed);
    public void CountStale() => Interlocked.Increment(ref _stale);
    public void CountTimerFault() => Interlocked.Increment(ref _timerFaults);
    public void CountFinishFault() => Interlocked.Increment(ref _finishFaults);
}

/// <summary>The Battle process's side of the match messages (<see cref="IBattleMatchLink"/>, on the link's reader thread).</summary>
internal sealed class BattleMatchLink : IBattleMatchLink
{
    private const int TickWindow = 2048;

    private readonly GameConnectionRegistry _mirror;
    private readonly ClientWeaponCatalog _weapons;
    private readonly LinkRepository _repository;
    private readonly GameReturnRegistry _returns;
    private readonly Func<CampaignMeleeLayouts> _layouts;
    private readonly ConcurrentDictionary<Guid, BattleRemoteMatch> _matches = new();
    private readonly object _ticksGate = new();
    private readonly (long At, int LateMs)[] _ticks = new (long, int)[TickWindow];
    private int _tickNext;
    private long _nextSurrogate;
    private IBattleMatchSends? _sends;

    public BattleMatchLink(BattleHandoffRegistry handoffs, GameConnectionRegistry mirror, ClientWeaponCatalog weapons,
        LinkRepository repository, GameReturnRegistry returns, BattleMatchTimes times, Func<CampaignMeleeLayouts>? layouts = null)
    {
        Handoffs = handoffs ?? throw new ArgumentNullException(nameof(handoffs));
        _mirror = mirror ?? throw new ArgumentNullException(nameof(mirror));
        _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _returns = returns ?? throw new ArgumentNullException(nameof(returns));
        Times = times ?? throw new ArgumentNullException(nameof(times));
        _layouts = layouts ?? (static () => CampaignRoomProtocol.Layouts);
        var rule = ArenaMatch.PersistenceRule;
        if ((rule & BattleProcessRules.BattlePersistence) != BattleProcessRules.BattlePersistence)
            throw new InvalidOperationException($"The matches of the Battle process need persistence merged and queued (now {rule}).");
        repository.UseSnapshot(CharacterOf);
    }

    public BattleHandoffRegistry Handoffs { get; }
    public BattleMatchTimes Times { get; }
    public BattleMatchCounters Counters { get; } = new();
    internal LinkLineBudgets Lines { get; } = new(TimeSpan.FromSeconds(1));

    public IBattleMatchSends Sends => _sends ?? throw new InvalidOperationException("The match link is not attached to the link.");

    /// <summary>The matches in this process (created, not yet left).</summary>
    public int ActiveMatches => _matches.Count;

    /// <summary>The sends, once the link server exists (before its routes are installed).</summary>
    public void Attach(IBattleMatchSends sends)
    {
        ArgumentNullException.ThrowIfNull(sends);
        if (Interlocked.CompareExchange(ref _sends, sends, null) is not null)
            throw new InvalidOperationException("The match link is attached once.");
    }

    internal bool TryGet(Guid matchId, out BattleRemoteMatch match) => _matches.TryGetValue(matchId, out match!);

    /// <summary>The matches in this process.</summary>
    internal IEnumerable<BattleRemoteMatch> Matches => _matches.Values;

    internal void Forget(BattleRemoteMatch match) =>
        _matches.TryRemove(new KeyValuePair<Guid, BattleRemoteMatch>(match.MatchId, match));

    public LinkCreateAnswer CreateMatch(CreateMatchMessage message, Guid? townStorage)
    {
        ArgumentNullException.ThrowIfNull(message);
        var sends = Sends;
        foreach (var superseded in message.Supersedes ?? [])
            if (_matches.TryGetValue(superseded, out var old))
            {
                Counters.CountSuperseded();
                Later(TimeSpan.Zero, () => old.Revoke(LinkWords.Superseded), $"the withdrawal of match {superseded}");
                // Its leases go now: the new match's leases for the same players are armed below.
                foreach (var seat in old.Seats)
                    Handoffs.TryRevoke(seat.CharacterId, old.Generation);
            }
        if (_matches.TryGetValue(message.MatchId, out var known))
            return LinkCreateAnswer.Of(new CreatedMessage(known.MatchId, sends.BattleEpoch, known.Generation, known.Seats.Length));
        if (_matches.Count >= Times.MaxMatches)
        {
            Counters.CountRefusedFull();
            Lines.Warn("full", $"Battle process: match {message.MatchId} refused: {_matches.Count} matches run here " +
                $"(maxRemoteMatches {Times.MaxMatches}); it starts in the town.");
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.Full);
        }
        var layouts = _layouts();
        var rules = RulesOf(message.Rules, layouts);
        var objects = ObjectsOf(layouts, rules.Map, rules.Variant);
        var seats = new BattleRemoteSeat[message.Participants.Length];
        var participants = new ArenaParticipant[message.Participants.Length];
        for (var index = 0; index < participants.Length; index++)
        {
            var link = message.Participants[index];
            var lease = message.Leases.SingleOrDefault(item => item.Admission.CharacterId == link.CharacterId)
                ?? throw new InvalidDataException($"Participant {link.Index} has no lease.");
            var town = lease.Admission;
            if (town.AccountId != link.AccountId || town.RoomId != message.RoomId || town.Generation != message.Generation ||
                town.SourceConnectionId != link.GameConnectionId)
                throw new InvalidDataException($"The lease of participant {link.Index} names another launch.");
            var surrogate = Interlocked.Increment(ref _nextSurrogate);
            seats[index] = new BattleRemoteSeat(link.Index, link.AccountId, link.CharacterId, surrogate, town);
            participants[index] = LinkMatchMap.ToParticipant(link, _weapons) with { GameConnectionId = surrogate };
        }
        if (message.Leases.Length != participants.Length)
            throw new InvalidDataException("A lease names no participant.");
        var remote = new BattleRemoteMatch(this, message, townStorage, seats);
        var match = new ArenaMatch(message.MatchId, remote, message.RoomId, message.Generation, message.Tier, participants, objects,
            ArenaBattleProtocol.LifeOf, rules: rules);
        remote.Match = match;
        if (!ArmLeases(message, seats))
        {
            Counters.CountRefusedLease();
            Lines.Warn("lease", $"Battle process: match {message.MatchId} refused: a player's Battle lease could not be armed " +
                "(a lease of an earlier launch is still live); it starts in the town.");
            return LinkCreateAnswer.Refuse(message.MatchId, LinkWords.Lease);
        }
        try
        {
            foreach (var seat in seats)
            {
                var lease = message.Leases.Single(item => item.Admission.CharacterId == seat.CharacterId);
                var standIn = new GameSessionContext(seat.Surrogate, LinkMatchMap.AddressOf(lease.Address))
                {
                    AccountId = seat.AccountId,
                    CharacterId = seat.CharacterId,
                };
                seat.StandIn = _mirror.Register(standIn, () => remote.Retire(seat));
            }
            ArenaProtocol.MirrorLaunchForBattleProcess(message.RoomId, message.Generation, remote.Players);
            match.UseServices(_repository, _returns);
            _matches[message.MatchId] = remote;
            ArenaBattleRegistry.Register(match);
        }
        catch
        {
            foreach (var seat in seats)
            {
                seat.StandIn?.Dispose();
                seat.StandIn = null;
                Handoffs.TryRevoke(seat.CharacterId, message.Generation);
            }
            ArenaProtocol.ForgetMirroredLaunch(message.RoomId, message.Generation, remote.Players);
            Forget(remote);
            throw;
        }
        Counters.CountCreated();
        Later(Times.StandInLife, remote.StandInsExpired, $"the stand-ins of match {message.MatchId}");
        ConsoleLog.Info($"Battle process: match {message.MatchId} created for town {message.GameEpoch:D}: {rules.Name}, room " +
            $"0x{message.RoomId:X8}, generation {message.Generation}, mode {rules.Mode}, map {rules.Map}, {rules.Bases.Count} bases, " +
            $"{rules.Sources.Count} NPC groups, {seats.Length} seat(s) (surrogates {seats.Min(item => item.Surrogate)}.." +
            $"{seats.Max(item => item.Surrogate)}).");
        return LinkCreateAnswer.Of(new CreatedMessage(message.MatchId, sends.BattleEpoch, message.Generation, seats.Length));
    }

    /// <summary>The rules as the town's launch makes them.</summary>
    internal static ArenaRules RulesOf(LinkRules link, CampaignMeleeLayouts layouts)
    {
        var rules = LinkMatchMap.ToRules(link);
        var sources = rules.Mode == ArenaBattleCodec.ArenaMode
            ? CampaignNpcPlanner.PlanArena(layouts, rules.Map, rules.Variant, rules.Bases)
            : CampaignNpcPlanner.Plan(layouts, rules.Map, rules.Variant, rules.Bases);
        if (ArenaBattleCodec.IsStrongholdArena(rules)) sources = ArenaBattleCodec.WithOfficerGuards(sources);
        return rules with
        {
            Sources = rules.Mode == ArenaBattleCodec.ArenaMode ? sources : ArenaBattleCodec.WithOfficerGuards(sources),
            SceneObjects = BattleSceneObjects.Of(rules.Map, rules.Variant),
            Layouts = layouts,
        };
    }

    /// <summary>The eight participant spawns of the map and variant (team p % 2, slot p / 2), as the launch takes them.</summary>
    internal static IReadOnlyList<CampaignMeleeObject> ObjectsOf(CampaignMeleeLayouts layouts, byte map, byte variant)
    {
        var objects = new List<CampaignMeleeObject>(ArenaBattleCodec.RoleCount);
        for (var index = 0; index < ArenaBattleCodec.RoleCount; index++)
            if (layouts.TryGetParticipant(map, variant, index % 2, index / 2, out var item))
                objects.Add(item);
        return objects.Count == ArenaBattleCodec.RoleCount
            ? objects
            : throw new InvalidDataException($"The layout of map {map} variant {variant} has no eight spawns here.");
    }

    /// <summary>Every seat's lease with its surrogate until the town's tick, or none of them.</summary>
    private bool ArmLeases(CreateMatchMessage message, BattleRemoteSeat[] seats)
    {
        var armed = new List<BattleRemoteSeat>(seats.Length);
        var now = Environment.TickCount64;
        foreach (var seat in seats)
        {
            var lease = message.Leases.Single(item => item.Admission.CharacterId == seat.CharacterId);
            var left = TimeSpan.FromMilliseconds(lease.ExpiresAtTick - now);
            var admission = new BattleAdmission(seat.AccountId, seat.CharacterId, message.RoomId, seat.Surrogate, message.Generation);
            if (left > TimeSpan.Zero && Handoffs.TryArm(admission, lease.Token, LinkMatchMap.AddressOf(lease.Address), left))
            {
                armed.Add(seat);
                continue;
            }
            foreach (var done in armed)
                Handoffs.TryRevoke(done.CharacterId, message.Generation);
            return false;
        }
        return true;
    }

    public void Revoke(RevokeMessage message)
    {
        if (!_matches.TryGetValue(message.MatchId, out var match) || match.GameEpoch != message.GameEpoch)
        {
            Counters.CountStale();
            return;
        }
        Counters.CountRevoked();
        Later(TimeSpan.Zero, () => match.Revoke(message.Reason), $"the revoke of match {message.MatchId}");
    }

    public void SourceClosed(SourceClosedMessage message)
    {
        if (!_matches.TryGetValue(message.MatchId, out var match) || match.GameEpoch != message.GameEpoch ||
            match.Seats.FirstOrDefault(seat => seat.CharacterId == message.CharacterId && seat.AccountId == message.AccountId &&
                seat.Town.SourceConnectionId == message.SourceConnectionId && match.Generation == message.Generation) is not { } seat)
        {
            Counters.CountStale();
            return;
        }
        if (match.SourceClosed(seat))
            Counters.CountSourceClosed();
    }

    public void Retired(RetiredMessage message)
    {
        foreach (var match in _matches.Values)
        {
            if (match.GameEpoch != message.GameEpoch || match.Generation != message.Generation)
                continue;
            if (match.Seats.FirstOrDefault(seat => seat.Town.SourceConnectionId == message.SourceConnectionId) is not { } seat)
                continue;
            if (!message.Done)
                Later(TimeSpan.Zero, () => match.OnRetired(seat, message), $"the retire answer of match {match.MatchId}");
            return;
        }
        Counters.CountStale();
    }

    public void Armed(ArmedMessage message)
    {
        if (_matches.TryGetValue(message.MatchId, out var match))
            match.OnArmed(message);
        else
            Counters.CountStale();
    }

    public void Durable(DurableMessage message)
    {
        if (_matches.TryGetValue(message.MatchId, out var match))
            match.OnDurable(message);
        else
            Counters.CountStale();
    }

    public void ReturnedToGame(ReturnedToGameMessage message)
    {
        if (message.BattleEpoch != Sends.BattleEpoch || !_matches.TryGetValue(message.MatchId, out var match))
        {
            Counters.CountStale();
            return;
        }
        Later(TimeSpan.Zero, () =>
        {
            if (match.Returned(message.AccountId, message.CharacterId))
                Counters.CountReturned();
        }, $"the Results return of match {message.MatchId}");
    }

    public IReadOnlyList<LiveEntry> Live() =>
        _matches.Values.Select(match => new LiveEntry(match.MatchId, LinkWords.KindMatch, match.GameEpoch, match.Phase)).ToArray();

    // ---- seats, timers, health

    /// <summary>
    /// Closes one seat's Battle connection on the thread pool: FIN after its queued pushes and, a grace later, the socket
    /// (<see cref="ArenaBattleChannel.CloseAfterPushesAsync"/>), whose close ends the read loop.
    /// </summary>
    public void CloseSeat(long connection, int characterId, Guid matchId, string why)
    {
        Counters.CountSeatClosed();
        _ = Task.Run(async () =>
        {
            try
            {
                var closed = await ArenaBattleChannel.CloseAfterPushesAsync(connection, Times.CloseGrace).ConfigureAwait(false);
                ConsoleLog.Info($"Battle[{connection}] closed by the Battle process (match {matchId}): {why}.");
                if (closed)
                    for (var wait = 0; wait < 20 && ArenaBattleChannel.IsAttached(connection); wait++)
                        await Task.Delay(50).ConfigureAwait(false);
                if (characterId > 0 && ArenaBattleChannel.IsAttached(connection))
                    BattleConnectionRetirement.Retire(characterId, TimeSpan.Zero);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Counters.CountTimerFault();
                Lines.Warn("close", $"Battle[{connection}] the close by the Battle process failed ({LinkLines.Describe(exception)}).");
            }
        });
    }

    public void Later(TimeSpan delay, Action action, string what)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay).ConfigureAwait(false);
                action();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Counters.CountTimerFault();
                Lines.Warn("timer", $"Battle process: {what} failed ({LinkLines.Describe(exception)}).");
            }
        });
    }

    /// <summary>One clock wake of a match: how late it came (the window's 99th percentile is the process's tick lag).</summary>
    internal void NoteTick(long lateMs)
    {
        lock (_ticksGate)
        {
            _ticks[_tickNext] = (Environment.TickCount64, (int)Math.Clamp(lateMs, 0, int.MaxValue));
            _tickNext = (_tickNext + 1) % _ticks.Length;
        }
    }

    /// <summary>
    /// For the health thread: the 99th percentile of the matches' tick lateness over <paramref name="window"/>, and the longest silence of
    /// a running match's clock (0 when none runs).
    /// </summary>
    internal (int LagP99Ms, long SilenceMs) Clocks(TimeSpan window)
    {
        var now = Environment.TickCount64;
        var from = now - (long)window.TotalMilliseconds;
        var late = new List<int>();
        lock (_ticksGate)
            foreach (var (at, lateMs) in _ticks)
                if (at != 0 && at >= from)
                    late.Add(lateMs);
        var lag = 0;
        if (late.Count > 0)
        {
            late.Sort();
            lag = late[Math.Clamp((int)Math.Ceiling(0.99 * late.Count) - 1, 0, late.Count - 1)];
        }
        long silence = 0;
        foreach (var match in _matches.Values)
        {
            var last = match.LastTick;
            if (last == 0 || match.HasStopped || match.ClockDead || match.Match?.ClockStopped != false)
                continue;
            silence = Math.Max(silence, (long)System.Diagnostics.Stopwatch.GetElapsedTime(last).TotalMilliseconds);
        }
        return (lag, silence);
    }

    /// <summary>The character of a seat in this process (its frozen loadout), for the storage reads the Battle protocol makes.</summary>
    private Domain.Character? CharacterOf(int accountId, int characterId)
    {
        foreach (var match in _matches.Values)
            foreach (var participant in match.Match?.Participants ?? [])
                if (participant.CharacterId == characterId && participant.AccountId == accountId && participant.Loadout is { } loadout)
                    return loadout.Character;
        return null;
    }
}
