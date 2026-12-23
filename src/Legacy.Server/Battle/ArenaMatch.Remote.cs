using System.Diagnostics;
using System.Net;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle;

/// <summary>
/// The other end of a match of the Battle process (<c>serve-battle</c>, battleProcess: separate): the town that gave the match its id and
/// its players' leases.
/// </summary>
internal interface IArenaRemote
{
    /// <summary>
    /// Once, after the outbound of the end left: the result (null when the end itself failed before it was made) and every seat whose
    /// Results and 64:02 wait for the town.
    /// </summary>
    void Finished(ArenaMatch match, ArenaRemoteFinish finish);

    /// <summary>
    /// <see cref="Finished"/> threw: true when the end had left for the town all the same; false when it never left (the seats are then
    /// closed without 64:02, as when the town does not arm in time).
    /// </summary>
    bool FinishFailed();

    /// <summary>The clock stopped (the end, or nobody in the battle): the seats linger, then the match leaves.</summary>
    void Stopped(ArenaMatch match);

    /// <summary>One wake of the match's clock, before its tick.</summary>
    void Ticked();

    /// <summary>
    /// The clock loop ended on an exception (no tick and no Stop ever again): its silence is no hang of the process, and the seats linger
    /// from here, then the match leaves.
    /// </summary>
    void ClockEnded();
}

/// <summary>One seat of a finished match whose 64:02 waits for the town.</summary>
internal sealed record ArenaRemoteSeat(int Participant, BattleAdmission Admission, byte[] Token, IPAddress Address,
    ArenaBattleResult Result, bool Loading);

/// <summary>The end of a match of the Battle process as the town gets it (<see cref="IArenaRemote.Finished"/>).</summary>
internal sealed record ArenaRemoteFinish(byte Code, long FinishedTick, BattleResult? Result, IReadOnlyList<ArenaResultRow> Rows,
    IReadOnlyList<ArenaRemoteSeat> Seats);

/// <summary>A match of the Battle process.</summary>
public sealed partial class ArenaMatch
{
    private readonly IArenaRemote? _remote;
    private Dictionary<long, List<byte[]>>? _remoteOutbound;
    private int _remoteSubmitted;
    private bool[]? _remoteArmed;
    private bool _remoteSeatsClosed;
    private static long _remoteResultsLost;

    /// <summary>A match of the Battle process.</summary>
    internal ArenaMatch(Guid id, IArenaRemote remote, int roomId, long generation, byte tier, IReadOnlyList<ArenaParticipant> participants,
        IReadOnlyList<Game.CampaignMeleeObject> objects, Func<ushort, ushort> lifeOfWeapon, Func<DateTimeOffset>? clock = null,
        ArenaRules? rules = null)
        : this(roomId, generation, tier, participants, objects, lifeOfWeapon, clock, rules,
            id == Guid.Empty ? throw new ArgumentException("A match of the Battle process carries the town's match id.", nameof(id)) : id)
    {
        _remote = remote ?? throw new ArgumentNullException(nameof(remote));
    }

    /// <summary>True for a match of the Battle process.</summary>
    internal bool IsRemote => _remote is not null;

    /// <summary>After the flush of the path whose outbound the end wrote into, once.</summary>
    private void SubmitRemote(Dictionary<long, List<byte[]>> outbound)
    {
        if (!ReferenceEquals(Volatile.Read(ref _remoteOutbound), outbound) || Interlocked.Exchange(ref _remoteSubmitted, 1) != 0)
            return;
        ArenaRemoteFinish? finish;
        lock (_gate)
            finish = RemoteFinishLocked();
        if (finish is null)
        {
            Interlocked.Increment(ref _remoteResultsLost);
            ConsoleLog.Error($"Arena match {Id}: the end left no held outcome; the town gets no result and no seat its 64:02.");
            return;
        }
        try
        {
            _remote!.Finished(this, finish);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            RemoteFinishFailed(finish, exception);
        }
        ResultSubmitted?.Invoke();
    }

    /// <summary>The end's hand-over to the town threw (outside the match lock, never out of the path of the end).</summary>
    private void RemoteFinishFailed(ArenaRemoteFinish finish, Exception exception)
    {
        if (_remote!.FinishFailed())
        {
            LastChance.GuardedLine(true, $"Arena match {Id}: the end went to the town, then its hand-over failed " +
                $"({exception.GetType().Name}).");
            return;
        }
        if (finish.Result is { } result)
            Reject(result);
        Interlocked.Increment(ref _remoteResultsLost);
        LastChance.GuardedLine(true, $"Arena match {Id}: the end could not be handed to the town ({exception.GetType().Name}): " +
            (finish.Result is null ? "no result was made" : "its result is written whole to stderr") +
            $"; {finish.Seats.Count} seat(s) closed without 64:02.");
    }

    private ArenaRemoteFinish? RemoteFinishLocked()
    {
        if (_held is not { } held || Outcome is not { } code)
            return null;
        var seats = new List<ArenaRemoteSeat>(held.Seats.Count);
        foreach (var (seat, result) in held.Seats)
            seats.Add(new ArenaRemoteSeat(seat.Participant, seat.Admission, seat.Token, seat.Address, result, false));
        if (_outcomeDeferred is { } deferred)
            for (var participant = 0; participant < deferred.Length; participant++)
                if (deferred[participant] is { } result && _seats[participant] is { Connected: true } seat &&
                    !held.Seats.Exists(item => ReferenceEquals(item.Seat, seat)))
                    seats.Add(new ArenaRemoteSeat(participant, seat.Admission, seat.Token, seat.Address, result, true));
        var finishedTick = Environment.TickCount64 - (long)Stopwatch.GetElapsedTime(held.FinishedAt).TotalMilliseconds;
        var rows = seats.Count > 0 ? seats[0].Result.Rows : [];
        return new ArenaRemoteFinish((byte)code, finishedTick, Volatile.Read(ref _prepared)?.Result, rows, seats);
    }

    /// <summary>The town armed the Results (one flag per seat of <see cref="ArenaRemoteFinish.Seats"/>, in order).</summary>
    internal int ReleaseRemote(IReadOnlyList<ArenaRemoteSeat> seats, IReadOnlyList<bool> armed, string why)
    {
        ArgumentNullException.ThrowIfNull(seats);
        ArgumentNullException.ThrowIfNull(armed);
        if (Volatile.Read(ref _held) is not { } held || !held.TryRelease())
            return -1;
        var packet = ArenaBattleCodec.BuildOutcome(held.Code);
        var released = new List<long>();
        var unarmed = new List<int>();
        var closed = false;
        lock (_gate)
        {
            var flags = new bool[ArenaBattleCodec.RoleCount];
            for (var index = 0; index < seats.Count && index < armed.Count; index++)
                if (seats[index].Participant is >= 0 and < ArenaBattleCodec.RoleCount)
                    flags[seats[index].Participant] = armed[index];
            _remoteArmed = flags;
            closed = _remoteSeatsClosed;
            if (!closed)
                foreach (var (seat, _) in held.Seats)
                {
                    if (!ReferenceEquals(_seats[seat.Participant], seat) || !seat.Connected)
                        continue;
                    if (!flags[seat.Participant])
                        unarmed.Add(seat.Participant);
                    SendAfterFinish(seat.Session.ConnectionId, [packet]);
                    released.Add(seat.Session.ConnectionId);
                }
        }
        if (closed)
            return 0;
        foreach (var participant in unarmed)
            ConsoleLog.Warning($"Arena match {Id}: the Results return of p{participant} could not be armed by the town.");
        ConsoleLog.Info($"Arena match {Id}: 64:02 released to {released.Count} seat(s) " +
            $"{Stopwatch.GetElapsedTime(held.FinishedAt).TotalMilliseconds:0} ms after the end ({why}).");
        if (released.Count == 0)
            return 0;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            foreach (var connection in released)
                SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                    TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
        });
        return released.Count;
    }

    /// <summary>
    /// The town did not arm the Results in time: no 64:02 will leave for this match; returns the Battle connections of the seats still
    /// connected, which the caller closes.
    /// </summary>
    internal IReadOnlyList<(int Participant, long Connection)> CloseSeatsRemote()
    {
        lock (_gate)
        {
            _remoteSeatsClosed = true;
            return OpenSeatsLocked();
        }
    }

    /// <summary>The seats still connected: participant and Battle connection.</summary>
    internal IReadOnlyList<(int Participant, long Connection)> OpenSeatsRemote()
    {
        lock (_gate)
            return OpenSeatsLocked();
    }

    private List<(int Participant, long Connection)> OpenSeatsLocked()
    {
        var open = new List<(int, long)>();
        foreach (var seat in _seats)
            if (seat is { Connected: true })
                open.Add((seat.Participant, seat.Session.ConnectionId));
        return open;
    }

    /// <summary>The Battle connection of a participant's seat while it is connected, else null.</summary>
    internal long? ConnectionOfRemote(int participant)
    {
        lock (_gate)
            return participant is >= 0 and < ArenaBattleCodec.RoleCount && _seats[participant] is { Connected: true } seat
                ? seat.Session.ConnectionId
                : null;
    }

    /// <summary>Whether any seat was ever bound (a player reached the battle).</summary>
    internal bool AnySeatBoundRemote
    {
        get
        {
            lock (_gate)
                return _seats.Any(seat => seat is not null);
        }
    }

    /// <summary>The town took the match back before any player reached it: the clock stops and the seats leave the registry.</summary>
    internal void StopRemote()
    {
        _loop?.Cancel();
        ArenaBattleRegistry.Remove(this);
    }

    /// <summary>
    /// Under the match lock, at a faulted end: the seat joins the held outcome (its 64:02 waits for the town's arming like every other
    /// seat's), never 64:02 by the short end.
    /// </summary>
    private void HoldRemote(Seat seat, ArenaBattleResult result) => (_held ??= new HeldOutcome((byte)(Outcome ?? 0))).Seats.Add((seat, result));

    /// <summary>Under the match lock, a seat that was loading at a faulted end, at its first report after the release.</summary>
    private void TellDeferredRemote(int participant, Seat seat, ArenaOutcomeCode code)
    {
        if (_remoteSeatsClosed)
            return;
        var armed = _remoteArmed?[participant] == true;
        var connection = seat.Session.ConnectionId;
        ArenaBattleChannel.TrySend(connection, [ArenaBattleCodec.BuildOutcome((byte)code)]);
        // The line is written on the thread pool, after the match lock (this runs inside it).
        var line = $"Arena match {Id}: p{participant} was loading at the end of the faulted battle; 64:02 code {(byte)code} " +
            "now, at its first report in the battle" + (armed ? "." : "; the town could not arm its Results return.");
        _ = Task.Run(async () =>
        {
            try
            {
                ConsoleLog.Info(line);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LastChance.GuardedLine(false, line);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
        });
    }

    /// <summary>A result the Battle process cannot hand to the town (it has no storage of its own): one error line.</summary>
    private void LoseRemoteResult()
    {
        Interlocked.Increment(ref _remoteResultsLost);
        ConsoleLog.Error($"Arena match {Id}: the receipt was not prepared as a result for the town (persistence {PersistenceRule}); " +
            "the Battle process keeps no records, so this match's records are lost.");
    }
}
