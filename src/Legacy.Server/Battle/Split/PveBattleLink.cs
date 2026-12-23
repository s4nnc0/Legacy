using System.Collections.Concurrent;
using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>Counts of the Campaign battles of the Battle process (read lock-free).</summary>
internal sealed class BattlePveCounters
{
    private long _created, _refusedFull, _refusedLease, _refusedPlan, _revoked, _superseded, _retires, _finished, _held,
        _released, _releaseFaults, _settleCap, _returnCap, _returned, _closed, _connectionsClosed, _stale, _timerFaults,
        _recordFaults, _recordSpilled, _unarmed, _retireFaults, _liveTimers;

    public long Created => Interlocked.Read(ref _created);
    public long RefusedFull => Interlocked.Read(ref _refusedFull);
    public long RefusedLease => Interlocked.Read(ref _refusedLease);
    public long RefusedPlan => Interlocked.Read(ref _refusedPlan);
    public long Revoked => Interlocked.Read(ref _revoked);
    public long Superseded => Interlocked.Read(ref _superseded);
    public long Retires => Interlocked.Read(ref _retires);

    /// <summary>Ends that reached the link (SoloFinished queued).</summary>
    public long Finished => Interlocked.Read(ref _finished);

    /// <summary>Ends whose 64:02, 64:03 and 64:04 were held for the town's arming.</summary>
    public long Held => Interlocked.Read(ref _held);

    /// <summary>Held ends pushed after the town's arming.</summary>
    public long Released => Interlocked.Read(ref _released);

    public long ReleaseFaults => Interlocked.Read(ref _releaseFaults);

    /// <summary>Battles whose connection was closed because the town did not arm their Results in time.</summary>
    public long SettleCap => Interlocked.Read(ref _settleCap);

    /// <summary>Battles whose connection was closed because their player had no Results login in time.</summary>
    public long ReturnCap => Interlocked.Read(ref _returnCap);

    /// <summary>SoloReturned that closed a connection.</summary>
    public long Returned => Interlocked.Read(ref _returned);

    public long Closed => Interlocked.Read(ref _closed);

    /// <summary>Battle connections the Battle process closed itself.</summary>
    public long ConnectionsClosed => Interlocked.Read(ref _connectionsClosed);

    /// <summary>Answers or notes for a battle or Battle process this process does not know (late or of another epoch).</summary>
    public long Stale => Interlocked.Read(ref _stale);

    public long TimerFaults => Interlocked.Read(ref _timerFaults);

    /// <summary>Ends whose record could not be handed to the link (the Battle protocol's storage call got an IOException).</summary>
    public long RecordFaults => Interlocked.Read(ref _recordFaults);

    /// <summary>Ends the outbox did not take, written to the spill alone.</summary>
    public long RecordSpilled => Interlocked.Read(ref _recordSpilled);

    /// <summary>
    /// Battles whose end did not reach the outbox (in the spill alone, or lost): nothing arms their Results, so their connection was closed
    /// without 64:02.
    /// </summary>
    public long Unarmed => Interlocked.Read(ref _unarmed);

    /// <summary>RetireSource sends that failed (the battle plays on; the town's source Game connection stays open).</summary>
    public long RetireFaults => Interlocked.Read(ref _retireFaults);

    /// <summary>Timers of the battles not yet run; a battle that leaves cancels its own.</summary>
    public long LiveTimers => Interlocked.Read(ref _liveTimers);

    public void CountCreated() => Interlocked.Increment(ref _created);
    public void CountRefusedFull() => Interlocked.Increment(ref _refusedFull);
    public void CountRefusedLease() => Interlocked.Increment(ref _refusedLease);
    public void CountRefusedPlan() => Interlocked.Increment(ref _refusedPlan);
    public void CountRevoked() => Interlocked.Increment(ref _revoked);
    public void CountSuperseded() => Interlocked.Increment(ref _superseded);
    public void CountRetire() => Interlocked.Increment(ref _retires);
    public void CountFinished() => Interlocked.Increment(ref _finished);
    public void CountHeld() => Interlocked.Increment(ref _held);
    public void CountReleased() => Interlocked.Increment(ref _released);
    public void CountReleaseFault() => Interlocked.Increment(ref _releaseFaults);
    public void CountSettleCap() => Interlocked.Increment(ref _settleCap);
    public void CountReturnCap() => Interlocked.Increment(ref _returnCap);
    public void CountReturned() => Interlocked.Increment(ref _returned);
    public void CountClosed() => Interlocked.Increment(ref _closed);
    public void CountConnectionClosed() => Interlocked.Increment(ref _connectionsClosed);
    public void CountStale() => Interlocked.Increment(ref _stale);
    public void CountTimerFault() => Interlocked.Increment(ref _timerFaults);
    public void CountRecordFault() => Interlocked.Increment(ref _recordFaults);
    public void CountRecordSpilled() => Interlocked.Increment(ref _recordSpilled);
    public void CountUnarmed() => Interlocked.Increment(ref _unarmed);
    public void CountRetireFault() => Interlocked.Increment(ref _retireFaults);
    public void CountTimerStarted() => Interlocked.Increment(ref _liveTimers);
    public void CountTimerEnded() => Interlocked.Decrement(ref _liveTimers);
}

/// <summary>What the Campaign battles of the Battle process send to the town.</summary>
internal interface IBattlePveSends
{
    /// <summary>This Battle process (SoloCreated names it; SoloReturned of another Battle process is stale).</summary>
    Guid BattleEpoch { get; }

    LinkEnqueue SoloFinished(SoloFinishedMessage message, Guid? storageIdentity);

    LinkEnqueue Closed(SoloClosedMessage message, TimeSpan lifetime);

    LinkEnqueue RetireSource(RetireSourceMessage message, TimeSpan lifetime);

    /// <summary>
    /// The last resort for an end the outbox did not take: its replay (without the arming) handed to the spill thread, which writes it to
    /// the disk.
    /// </summary>
    bool SpillOnly(SoloFinishedMessage message, Guid? storageIdentity);
}

/// <summary>The sends of a live link server.</summary>
internal sealed class LinkServerPveSends(LinkServer server) : IBattlePveSends
{
    public Guid BattleEpoch => server.Self.Epoch;

    public LinkEnqueue SoloFinished(SoloFinishedMessage message, Guid? storageIdentity) =>
        LinkPveSend.SoloFinished(server, message, storageIdentity);

    public LinkEnqueue Closed(SoloClosedMessage message, TimeSpan lifetime) => LinkPveSend.Closed(server, message, lifetime);

    public LinkEnqueue RetireSource(RetireSourceMessage message, TimeSpan lifetime) =>
        LinkMatchSend.RetireSource(server, message, lifetime);

    public bool SpillOnly(SoloFinishedMessage message, Guid? storageIdentity)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message with { Arm = null, Replay = true },
            LinkPveJsonContext.Default.SoloFinishedMessage);
        var entry = new LinkOutboxEntry
        {
            Type = LinkType.SoloFinished,
            Key = LinkPveKeys.Launch(message.LaunchId),
            Payload = payload,
            ReplayPayload = payload,
            IsResult = true,
            StorageIdentity = storageIdentity,
            Required = LinkConfirm.Armed | LinkConfirm.Durable,
            CreatedAt = Environment.TickCount64,
            AtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        var spill = server.Spill;
        return spill.Queue.TryWrite(() =>
        {
            try
            {
                spill.AppendNow(entry);
                server.Counters.CountSpilled();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                server.Lines.Error("solo-spill-only", $"Battle spill: the end of Campaign battle {message.LaunchId} could not be written " +
                    $"({LinkLines.Describe(exception)}); it is lost.");
            }
        });
    }
}

/// <summary>The times of a Campaign battle of the Battle process (<see cref="BattleProcessLinkOptions"/>).</summary>
internal sealed record BattlePveTimes(TimeSpan SettleCap, TimeSpan ReturnCap, TimeSpan Linger, TimeSpan StandInLife,
    TimeSpan SettleGrace, TimeSpan CloseGrace, TimeSpan ClosedLife, int MaxSolos)
{
    public static BattlePveTimes Of(BattleProcessLinkOptions link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new BattlePveTimes(TimeSpan.FromSeconds(link.SettleCapSeconds), TimeSpan.FromSeconds(link.ReturnCapSeconds),
            TimeSpan.FromSeconds(link.SeatLingerSeconds), BattleMatchTimes.DefaultStandInLife, TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(80), link.MaxRemoteSolos);
    }

    /// <summary>The longest life of a battle: its creation window, its time limit and its end's windows.</summary>
    public TimeSpan LifeOf(CampaignBattlePlan plan) =>
        StandInLife + TimeSpan.FromSeconds(plan.TimeLimitSeconds) + SettleCap + ReturnCap + Linger;

    /// <summary>The shortest time limit testing.campaignTimeLimit takes.</summary>
    public const int MinimumTimeLimit = 30;

    /// <summary>
    /// testing.campaignTimeLimit as serve-battle runs with it: 0 (the room's own limit) or 30..3600 seconds; anything else is an
    /// <see cref="InvalidDataException"/> naming the field.
    /// </summary>
    public static int TimeLimitOf(TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(testing);
        var seconds = testing.CampaignTimeLimit;
        if (seconds != 0 && seconds is < MinimumTimeLimit or > LinkPveLimits.TimeLimitSeconds)
            throw new InvalidDataException($"testing.campaignTimeLimit must be 0 (the room's own limit) or {MinimumTimeLimit}.." +
                $"{LinkPveLimits.TimeLimitSeconds} seconds; the configuration gives {seconds}.");
        return seconds;
    }
}

/// <summary>The Battle process's side of the Campaign battles (<see cref="IBattlePveLink"/>, on the link's reader thread).</summary>
internal sealed class BattlePveLink : IBattlePveLink
{
    /// <summary>The first surrogate connection of a Campaign battle.</summary>
    public const long SurrogateBase = 1L << 48;

    private readonly GameConnectionRegistry _mirror;
    private readonly ClientWeaponCatalog _weapons;
    private readonly Func<CampaignMeleeLayouts> _layouts;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, BattleRemoteSolo> _solos = new();
    private readonly ConcurrentDictionary<long, BattleRemoteSolo> _byKey = new();
    private readonly ConcurrentDictionary<int, BattleRemoteSolo> _byCharacter = new();
    private readonly int _timeLimitSeconds;
    private long _nextSurrogate = SurrogateBase;
    private int _active;
    private IBattlePveSends? _sends;

    public BattlePveLink(BattleHandoffRegistry handoffs, GameConnectionRegistry mirror, ClientWeaponCatalog weapons,
        LinkRepository repository, BattlePveTimes times, Func<CampaignMeleeLayouts>? layouts = null, int timeLimitSeconds = 0)
    {
        Handoffs = handoffs ?? throw new ArgumentNullException(nameof(handoffs));
        _mirror = mirror ?? throw new ArgumentNullException(nameof(mirror));
        _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
        ArgumentNullException.ThrowIfNull(repository);
        Times = times ?? throw new ArgumentNullException(nameof(times));
        _layouts = layouts ?? (static () => CampaignRoomProtocol.Layouts);
        _timeLimitSeconds = timeLimitSeconds is 0 or (>= BattlePveTimes.MinimumTimeLimit and <= LinkPveLimits.TimeLimitSeconds)
            ? timeLimitSeconds
            : throw new ArgumentOutOfRangeException(nameof(timeLimitSeconds));
        repository.UseSolos(CharacterOf, this);
        if (_timeLimitSeconds > 0)
            ConsoleLog.Warning($"Battle process: the Campaign battles built here end after {_timeLimitSeconds} s " +
                $"(testing.campaignTimeLimit), not after the room's {CampaignRoomProtocol.TimeLimitSeconds} s.");
    }

    public BattleHandoffRegistry Handoffs { get; }
    public BattlePveTimes Times { get; }
    public BattlePveCounters Counters { get; } = new();
    internal LinkLineBudgets Lines { get; } = new(TimeSpan.FromSeconds(1));

    public IBattlePveSends Sends => _sends ?? throw new InvalidOperationException("The Campaign link is not attached to the link.");

    /// <summary>The Campaign battles in this process (created, not yet left); lock-free, for the health snapshot.</summary>
    public int ActiveSolos => Volatile.Read(ref _active);

    /// <summary>The sends, once the link server exists (before its routes are installed).</summary>
    public void Attach(IBattlePveSends sends)
    {
        ArgumentNullException.ThrowIfNull(sends);
        if (Interlocked.CompareExchange(ref _sends, sends, null) is not null)
            throw new InvalidOperationException("The Campaign link is attached once.");
    }

    internal bool TryGet(Guid launchId, out BattleRemoteSolo solo) => _solos.TryGetValue(launchId, out solo!);

    /// <summary>The battles in this process.</summary>
    internal IEnumerable<BattleRemoteSolo> Solos => _solos.Values;

    internal void Forget(BattleRemoteSolo solo)
    {
        if (_solos.TryRemove(new KeyValuePair<Guid, BattleRemoteSolo>(solo.LaunchId, solo)))
            Interlocked.Decrement(ref _active);
        _byKey.TryRemove(new KeyValuePair<long, BattleRemoteSolo>(solo.BattleKey, solo));
        _byCharacter.TryRemove(new KeyValuePair<int, BattleRemoteSolo>(solo.CharacterId, solo));
    }

    public LinkSoloAnswer CreateSolo(CreateSoloMessage message, Guid? townStorage)
    {
        ArgumentNullException.ThrowIfNull(message);
        var sends = Sends;
        var town = message.Lease.Admission;
        if (message.Supersedes is { } supersedes && _solos.TryGetValue(supersedes, out var old) && old.GameEpoch == message.GameEpoch &&
            old.CharacterId == town.CharacterId && old.AccountId == town.AccountId)
        {
            // The earlier launch goes before this one is armed: its unused lease, plan, stand-in and copy of the launch.
            Counters.CountSuperseded();
            old.Withdraw(LinkWords.Superseded);
        }
        if (_solos.TryGetValue(message.LaunchId, out var known))
            return LinkSoloAnswer.Of(new SoloCreatedMessage(known.LaunchId, sends.BattleEpoch, known.Generation));
        if (ActiveSolos >= Times.MaxSolos)
        {
            Counters.CountRefusedFull();
            Lines.Warn("full", $"Battle process: Campaign battle {message.LaunchId} refused: {ActiveSolos} Campaign battles run here " +
                $"(maxRemoteSolos {Times.MaxSolos}); it starts in the town.");
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.Full);
        }
        CampaignBattlePlan plan;
        try
        {
            plan = LinkPveMap.ToPlan(message.Plan, _layouts());
            // A configured shorter battle (testing.campaignTimeLimit): the 02:06 world section and the deadline.
            if (_timeLimitSeconds > 0)
                plan = plan with { TimeLimitSeconds = _timeLimitSeconds };
        }
        catch (InvalidDataException)
        {
            Counters.CountRefusedPlan();
            Lines.Warn("plan", $"Battle process: Campaign battle {message.LaunchId} refused: the melee layouts here give no battle for " +
                $"map {message.Plan.Map}, variant {message.Plan.Variant}; it starts in the town.");
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkPveWords.NoPlan);
        }
        var character = LinkPveMap.ToCharacter(message.Character, message.EquippedWeapon);
        if (!_weapons.TryGet(character.WeaponId, out _))
            throw new InvalidDataException($"Weapon {character.WeaponId} of character {character.Id} is not in this process's catalog.");
        var surrogate = Interlocked.Increment(ref _nextSurrogate);
        var solo = new BattleRemoteSolo(this, message, townStorage, surrogate, plan, character);
        var left = message.Lease.ExpiresAtTick - Environment.TickCount64;
        if (left <= 0 || !Handoffs.TryArm(solo.Admission, message.Lease.Token, LinkMatchMap.AddressOf(message.Lease.Address),
                TimeSpan.FromMilliseconds(left)))
        {
            Counters.CountRefusedLease();
            Lines.Warn("lease", $"Battle process: Campaign battle {message.LaunchId} refused: the player's Battle lease could not be armed " +
                "(a lease of an earlier launch is still live, or the town's lease has ended); it starts in the town.");
            return LinkSoloAnswer.Refuse(message.LaunchId, LinkWords.Lease);
        }
        try
        {
            lock (_gate)
            {
                _solos[message.LaunchId] = solo;
                _byKey[solo.BattleKey] = solo;
                _byCharacter[solo.CharacterId] = solo;
                Interlocked.Increment(ref _active);
            }
            if (BattleGearColours.InBattle) BattleGearColours.Attach(plan, message.GearColours);
            if (CampaignGearResist.On) CampaignGearResist.Attach(plan, message.GearResist);
            CampaignBattleRegistry.Register(solo.Admission, plan);
            var standIn = new GameSessionContext(surrogate, LinkMatchMap.AddressOf(message.Lease.Address))
            {
                AccountId = solo.AccountId,
                CharacterId = solo.CharacterId,
            };
            solo.UseStandIn(_mirror.Register(standIn, solo.Retire));
            ArenaProtocol.MirrorLaunchForBattleProcess(solo.RoomId, solo.Generation, solo.Players);
        }
        catch
        {
            solo.Leave(LinkWords.Revoked);
            throw;
        }
        Counters.CountCreated();
        // Both end with the battle (Leave cancels them): a launch withdrawn or superseded keeps no timer, plan or character.
        Later(Times.StandInLife, solo.StandInExpired, $"the stand-in of Campaign battle {message.LaunchId}", solo.Timers);
        Later(Times.LifeOf(plan), solo.LifeEnded, $"the life of Campaign battle {message.LaunchId}", solo.Timers);
        ConsoleLog.Info($"Battle process: Campaign battle {message.LaunchId} created for town {message.GameEpoch:D}: Campaign " +
            $"{plan.Campaign}, front {plan.Front}, side {plan.Side}, room 0x{solo.RoomId:X8}, generation {solo.Generation}, map " +
            $"{plan.Map}, variant {plan.Variant}, {plan.Bases.Count} bases, {plan.Sources.Count} NPC groups, time limit " +
            $"{plan.TimeLimitSeconds} s, character " +
            $"{solo.CharacterId} (surrogate {surrogate}).");
        return LinkSoloAnswer.Of(new SoloCreatedMessage(message.LaunchId, sends.BattleEpoch, solo.Generation));
    }

    // ---- the town's notes and answers

    public void Revoke(SoloRevokeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_solos.TryGetValue(message.LaunchId, out var solo) || solo.GameEpoch != message.GameEpoch)
        {
            Counters.CountStale();
            return;
        }
        Counters.CountRevoked();
        solo.Withdraw(message.Reason);
    }

    public bool Retired(RetiredMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        foreach (var solo in _solos.Values)
        {
            if (solo.GameEpoch != message.GameEpoch || solo.Generation != message.Generation ||
                solo.Town.SourceConnectionId != message.SourceConnectionId)
                continue;
            if (!message.Done)
                solo.OnRetired(message);
            return true;
        }
        return false;
    }

    public void Armed(SoloArmedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_solos.TryGetValue(message.LaunchId, out var solo))
            solo.OnArmed(message);
        else
            Counters.CountStale();
    }

    public void Durable(SoloDurableMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_solos.TryGetValue(message.LaunchId, out var solo))
            solo.OnDurable(message);
        else
            Counters.CountStale();
    }

    public void Returned(SoloReturnedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.BattleEpoch != Sends.BattleEpoch || !_solos.TryGetValue(message.LaunchId, out var solo))
        {
            Counters.CountStale();
            return;
        }
        if (solo.Returned(message.AccountId, message.CharacterId))
            Counters.CountReturned();
        else
            Counters.CountStale();
    }

    public IReadOnlyList<LiveEntry> Live() =>
        _solos.Values.Select(solo => new LiveEntry(solo.LaunchId, LinkPveWords.KindSolo, solo.GameEpoch, solo.Phase)).ToArray();

    // ---- the end (the Battle protocol's own calls)

    internal bool Record(int accountId, int characterId, long battleKey)
    {
        BattleRemoteSolo? solo = null;
        SoloFinishedMessage? message = null;
        try
        {
            // Taken in every case: the result the end armed in this process's own table never waits there for a login.
            var taken = CampaignBattleResults.TryTake(accountId, characterId, out var result);
            if (_byKey.TryGetValue(battleKey, out var known) && known.CharacterId == characterId && known.AccountId == accountId &&
                !known.Closed)
                solo = known;
            if (solo is not null && taken)
                message = solo.FinishMessage(result);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            solo?.FinishUnarmed(spilled: false);
            Counters.CountRecordFault();
            Lines.Error("record", $"Battle process: the end of the Campaign battle of character {characterId} (battle key {battleKey}) " +
                $"could not be made ({LinkLines.Describe(exception)}); no result goes to the town.");
            throw new IOException($"The end of battle {battleKey} could not be made.", exception);
        }
        if (solo is null || message is null)
        {
            solo?.FinishUnarmed(spilled: false);
            Counters.CountRecordFault();
            Lines.Error("record", $"Battle process: the end of a Campaign battle of character {characterId} (battle key {battleKey}) " +
                (solo is null ? "names no Campaign battle of this process" : "has no result where the end leaves it") +
                "; no result goes to the town.");
            throw new IOException($"Battle {battleKey} has no Campaign battle or result in the Battle process.");
        }
        Exception? queueFault = null;
        try
        {
            Sends.SoloFinished(message, solo.Storage);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            queueFault = exception;
        }
        if (queueFault is null)
        {
            solo.Finish(message);
            if (LinkPveLimits.CheckFinished(message) is { } problem)
                // The town answers it SoloArmed{error} and still hands the record to its storage, which checks it again.
                Lines.Error("finished-bounds", $"Battle process: the end of Campaign battle {solo.LaunchId} is out of bounds ({problem}); " +
                    "the town arms nothing for it.");
            return true;
        }
        // The outbox did not take the end: its replay (without the arming) goes to the spill alone.
        Counters.CountRecordFault();
        bool spilled;
        Exception? spillFault = null;
        try
        {
            spilled = Sends.SpillOnly(message, solo.Storage);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            spillFault = exception;
            spilled = false;
        }
        solo.FinishUnarmed(spilled);
        if (spilled)
            Counters.CountRecordSpilled();
        Lines.Error("finished-queue", $"Battle process: the end of Campaign battle {solo.LaunchId} could not be queued " +
            $"({LinkLines.Describe(queueFault)}); " + (spilled
                ? "it goes to the spill, without its arming (the town gets it after the next handshake)"
                : spillFault is not null
                    ? $"the spill failed too ({LinkLines.Describe(spillFault)}); it is lost"
                    : "the spill did not take it either; it is lost") +
            ". Its Battle connection closes without 64:02.");
        if (!spilled)
            throw new IOException($"The end of Campaign battle {solo.LaunchId} reached neither the outbox nor the spill.", queueFault);
        return true;
    }

    internal bool TryHold(BattleSessionContext session, byte outcome)
    {
        if (session.Admission is not { } admission ||
            !_byKey.TryGetValue(LinkPveLimits.BattleKey(admission.RoomId, admission.Generation), out var solo) ||
            solo.Surrogate != admission.SourceConnectionId || solo.CharacterId != admission.CharacterId)
            return false;
        return solo.Hold(session.ConnectionId, outcome);
    }

    /// <summary>The character of a battle in this process (the town's copy), for the storage reads the Battle protocol makes.</summary>
    private Character? CharacterOf(int accountId, int characterId) =>
        _byCharacter.TryGetValue(characterId, out var solo) && solo.AccountId == accountId && !solo.Closed ? solo.Character : null;

    /// <summary>Whether <paramref name="solo"/> is the latest battle of its character here.</summary>
    internal bool IsLatest(BattleRemoteSolo solo) =>
        _byCharacter.TryGetValue(solo.CharacterId, out var latest) ? ReferenceEquals(latest, solo) : !solo.Closed;

    // ---- connections, timers

    /// <summary>Closes the Battle connection of <paramref name="solo"/> on the thread pool.</summary>
    internal void CloseBattleConnection(BattleRemoteSolo solo, long connection, string why)
    {
        Counters.CountConnectionClosed();
        var characterId = solo.CharacterId;
        _ = Task.Run(async () =>
        {
            try
            {
                var closed = connection > 0 &&
                    await ArenaBattleChannel.CloseAfterPushesAsync(connection, Times.CloseGrace).ConfigureAwait(false);
                ConsoleLog.Info($"Battle[{(connection > 0 ? connection.ToString() : "?")}] closed by the Battle process (Campaign " +
                    $"battle {solo.LaunchId}): {why}.");
                if (closed)
                    for (var wait = 0; wait < 20 && ArenaBattleChannel.IsAttached(connection); wait++)
                        await Task.Delay(50).ConfigureAwait(false);
                if (connection > 0 ? ArenaBattleChannel.IsAttached(connection) : IsLatest(solo))
                    BattleConnectionRetirement.Retire(characterId, TimeSpan.Zero);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Counters.CountTimerFault();
                Lines.Warn("close", $"Battle process: the close of the connection of Campaign battle {solo.LaunchId} failed " +
                    $"({LinkLines.Describe(exception)}).");
            }
        });
    }

    internal void Later(TimeSpan delay, Action action, string what, CancellationToken cancel = default)
    {
        Counters.CountTimerStarted();
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancel).ConfigureAwait(false);
                if (!cancel.IsCancellationRequested)
                    action();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Counters.CountTimerFault();
                Lines.Warn("timer", $"Battle process: {what} failed ({LinkLines.Describe(exception)}).");
            }
            finally
            {
                Counters.CountTimerEnded();
            }
        }, CancellationToken.None);
    }
}
