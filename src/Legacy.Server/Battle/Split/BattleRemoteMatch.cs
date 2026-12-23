using System.Diagnostics;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>One seat of a match of the Battle process: the town's admission and the Battle process's surrogate.</summary>
internal sealed class BattleRemoteSeat(int participant, int accountId, int characterId, long surrogate, LinkAdmission town)
{
    public int Participant { get; } = participant;
    public int AccountId { get; } = accountId;
    public int CharacterId { get; } = characterId;

    /// <summary>The seat's connection in the Battle process's own registries (its stand-in and its lease), never the town's.</summary>
    public long Surrogate { get; } = surrogate;

    /// <summary>The town's admission of the seat: its own Game connection and the launch generation.</summary>
    public LinkAdmission Town { get; } = town;

    /// <summary>The stand-in's registration in the mirror (null once retired, closed or expired).</summary>
    public IDisposable? StandIn { get; set; }

    /// <summary>The seat's bootstrap retired its source (RetireSource sent).</summary>
    public bool Retired { get; set; }
}

/// <summary>
/// A match of the Battle process from the link's side (<see cref="IArenaRemote"/>): the seats with their surrogates and the town's
/// admissions, and the end of the match on the town's answers.
/// </summary>
internal sealed class BattleRemoteMatch : IArenaRemote
{
    /// <summary>The word a line names for an answer word the link does not define.</summary>
    internal const string OtherWord = "other";

    private readonly object _gate = new();
    private readonly BattleMatchLink _link;
    private ArenaRemoteFinish? _finish;
    private string? _armed;
    private bool[] _armedSeats = [];
    private string? _durable;
    private bool _released, _seatsClosed, _stopped, _closed, _finishSent, _returnCapDue;
    private long _lastTick;
    private int _clockDead;

    /// <summary>Environment.TickCount64 at which the lingering match leaves; 0 before the linger began.</summary>
    private long _lingerDue;

    public BattleRemoteMatch(BattleMatchLink link, CreateMatchMessage message, Guid? storage, BattleRemoteSeat[] seats)
    {
        _link = link;
        MatchId = message.MatchId;
        GameEpoch = message.GameEpoch;
        Storage = storage ?? message.StorageIdentity;
        RoomId = message.RoomId;
        Generation = message.Generation;
        Seats = seats;
        Players = seats.Select(seat => (seat.Surrogate, seat.AccountId, seat.CharacterId)).ToArray();
        CreatedTick = Environment.TickCount64;
    }

    public Guid MatchId { get; }
    public Guid GameEpoch { get; }

    /// <summary>The town's storage the result belongs to (the Hello of the link the match came on).</summary>
    public Guid? Storage { get; }

    public int RoomId { get; }
    public long Generation { get; }
    public BattleRemoteSeat[] Seats { get; }
    public long CreatedTick { get; }

    /// <summary>The copy of the launch the mirror's checks read (<see cref="ArenaProtocol.MirrorLaunchForBattleProcess"/>).</summary>
    public (long Connection, int Account, int Character)[] Players { get; }

    public ArenaMatch Match { get; set; } = null!;

    /// <summary>Whether the match has left the Battle process.</summary>
    public bool Closed { get { lock (_gate) return _closed; } }

    /// <summary>
    /// For Welcome, without the match lock: finished once the end came (or the clock stopped), playing once a seat's bootstrap retired its
    /// source, else waiting.
    /// </summary>
    public string Phase
    {
        get
        {
            lock (_gate)
                return _finish is not null || _stopped ? LinkWords.PhaseFinished
                    : Seats.Any(seat => seat.Retired) ? LinkWords.PhasePlaying : LinkWords.PhaseWaiting;
        }
    }

    /// <summary>The Stopwatch time of the last clock wake (0 before the first).</summary>
    public long LastTick => Interlocked.Read(ref _lastTick);

    /// <summary>Whether the match's clock stopped (its end, or nobody in the battle).</summary>
    public bool HasStopped { get { lock (_gate) return _stopped; } }

    // ---- the match's calls (IArenaRemote), outside its lock

    public void Ticked()
    {
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Exchange(ref _lastTick, now);
        if (last != 0)
            _link.NoteTick((long)(Stopwatch.GetElapsedTime(last, now) - ArenaMatch.TickInterval).TotalMilliseconds);
    }

    /// <summary>Whether the match's clock loop ended on an exception (its silence then says nothing of the process).</summary>
    public bool ClockDead => Volatile.Read(ref _clockDead) != 0;

    /// <summary>The clock loop ended on an exception.</summary>
    public void ClockEnded()
    {
        Volatile.Write(ref _clockDead, 1);
        BeginLinger();
    }

    public void Finished(ArenaMatch match, ArenaRemoteFinish finish)
    {
        var times = _link.Times;
        var armBy = finish.FinishedTick + (long)times.SettleCap.TotalMilliseconds;
        var arms = new List<LinkSeatArm>(finish.Seats.Count);
        var kept = new List<ArenaRemoteSeat>(finish.Seats.Count);
        foreach (var seat in finish.Seats)
        {
            var remote = SeatOf(seat.Participant);
            if (remote is null || remote.CharacterId != seat.Admission.CharacterId)
                continue;
            arms.Add(new LinkSeatArm(remote.Town, seat.Token, seat.Address.ToString(), LinkMatchMap.ToLink(seat.Result)));
            kept.Add(seat);
        }
        lock (_gate)
        {
            if (_finish is not null || _closed)
                return;
            // The town's flags follow the arms: the seats released later are exactly these, in this order.
            _finish = finish with { Seats = kept };
            // A clock that ended before this end began the linger: the seats linger from this end on (the arming, 64:02 and the Results
            // return come after it).
            if (_lingerDue != 0)
                _lingerDue = Math.Max(_lingerDue, Environment.TickCount64 + (long)times.SeatLinger.TotalMilliseconds);
        }
        var message = new MatchFinishedMessage(MatchId, GameEpoch, _link.Sends.BattleEpoch, RoomId, Generation, finish.FinishedTick,
            armBy, finish.Result is { } result ? LinkMatchMap.ToLink(result) : null, finish.Rows.Select(LinkMatchMap.ToLink).ToArray(),
            [.. arms], false);
        var sent = arms.Count > 0 || message.Result is not null;
        if (sent)
        {
            _link.Sends.MatchFinished(message, Storage, times.SettleCap);
            lock (_gate)
                _finishSent = true;
            if (arms.Count > 0)
                _link.Later(TimeSpan.FromMilliseconds(Math.Max(0, armBy - Environment.TickCount64)) + times.SettleGrace, SettleCapPassed,
                    $"the arming deadline of match {MatchId}");
        }
        // The lines come after the end left: a line that cannot be written never keeps the end from the town.
        if (arms.Count != finish.Seats.Count)
            _link.Lines.Error("arms", $"Battle process: match {MatchId} ends with {finish.Seats.Count - arms.Count} seat(s) of no " +
                "known player; those get no Results.");
        if (LinkMatchLimits.CheckArms(message) is { } problem)
            _link.Lines.Error("arms-bounds", $"Battle process: match {MatchId} ends with arms out of bounds ({problem}).");
        _link.Counters.CountFinished(message.Result is not null);
        ConsoleLog.Info($"Battle process: match {MatchId} ended (code {finish.Code}): " +
            (message.Result is null ? "no result (its end failed before the result was made)" : "its result") +
            $" and {arms.Count} seat(s) go to the town; 64:02 waits for the town's arming (deadline {times.SettleCap.TotalSeconds:0} s).");
    }

    /// <summary>The end could not be handed to the town (<see cref="Finished"/> threw).</summary>
    public bool FinishFailed()
    {
        lock (_gate)
        {
            if (_finishSent)
                return true;
            if (_seatsClosed || _closed)
                return false;
            _seatsClosed = true;
        }
        _link.Counters.CountFinishFault();
        _link.Later(TimeSpan.Zero, () => CloseSeats(Match.CloseSeatsRemote(), "the end of the match could not go to the town"),
            $"the close of match {MatchId}");
        return false;
    }

    public void Stopped(ArenaMatch match)
    {
        lock (_gate)
        {
            if (_stopped)
                return;
            _stopped = true;
        }
        BeginLinger();
    }

    /// <summary>The linger, once: seatLingerSeconds from now (an end of the match after it moves it to that end).</summary>
    private void BeginLinger()
    {
        lock (_gate)
        {
            if (_lingerDue != 0 || _closed)
                return;
            _lingerDue = Environment.TickCount64 + (long)_link.Times.SeatLinger.TotalMilliseconds;
        }
        _link.Later(_link.Times.SeatLinger, LingerPassed, $"the linger of match {MatchId}");
    }

    private void LingerPassed()
    {
        long left;
        lock (_gate)
            left = _lingerDue - Environment.TickCount64;
        if (left > 0)
            _link.Later(TimeSpan.FromMilliseconds(left), LingerPassed, $"the linger of match {MatchId}");
        else
            Leave(LinkWords.Linger);
    }

    // ---- the town's answers

    /// <summary>Armed: armed or error release 64:02 (with Durable or after durableCapSeconds); late or replay close the seats.</summary>
    public void OnArmed(ArmedMessage message)
    {
        bool release, close, durableWait;
        lock (_gate)
        {
            if (_finish is null || _armed is not null || _closed)
                return;
            _armed = message.Outcome;
            var count = _finish.Seats.Count;
            _armedSeats = new bool[count];
            for (var index = 0; index < count && index < (message.Seats?.Length ?? 0); index++)
                _armedSeats[index] = message.Seats![index];
            var arming = message.Outcome is LinkWords.Armed or LinkWords.ArmError;
            close = !arming && !_seatsClosed;
            if (close)
                _seatsClosed = true;
            release = arming && !_released && !_seatsClosed && (_durable is not null || _finish.Result is null);
            durableWait = arming && !release && !_released && !_seatsClosed;
            if (release)
                _released = true;
            _returnCapDue = arming;
        }
        if (message.Outcome is not (LinkWords.Armed or LinkWords.ArmError))
        {
            // A word of the peer names a line budget only when it is one of the known ones (the budgets stay bounded).
            var word = message.Outcome is LinkWords.ArmLate or LinkWords.Replay ? message.Outcome : OtherWord;
            _link.Lines.Warn("armed-" + word, $"Battle process: the town answered {word} for match {MatchId}: " +
                "no 64:02; the seats are closed.");
        }
        else if (message.Outcome == LinkWords.ArmError)
            _link.Lines.Warn("armed-error", $"Battle process: the town's arming of match {MatchId} failed; 64:02 goes all the same " +
                "(the Results login is refused).");
        if (close)
            _link.Later(TimeSpan.Zero, () => CloseSeats(Match.CloseSeatsRemote(), "the town did not arm its Results"),
                $"the close of match {MatchId}");
        if (release)
            Release("the town armed the Results and holds the result");
        if (durableWait)
            _link.Later(_link.Times.DurableCap, () => DurableCapPassed(), $"the durable wait of match {MatchId}");
        if (message.Outcome is LinkWords.Armed or LinkWords.ArmError)
            _link.Later(_link.Times.ReturnCap, ReturnCapPassed, $"the Results return of match {MatchId}");
    }

    /// <summary>Durable: with Armed, 64:02 now; refused is one error line (the town keeps the result in its rejected file).</summary>
    public void OnDurable(DurableMessage message)
    {
        bool release;
        lock (_gate)
        {
            if (_finish is null || _closed)
                return;
            _durable ??= message.Outcome;
            release = _armed is LinkWords.Armed or LinkWords.ArmError && !_released && !_seatsClosed;
            if (release)
                _released = true;
        }
        if (message.Outcome == LinkWords.Refused)
            _link.Lines.Error("durable-refused", $"Battle process: the town refused the result of match {MatchId} (its rejected file " +
                "keeps it); the Battle process drops it.");
        if (release)
            Release($"the town armed the Results; the storage: {message.Outcome}");
    }

    private void DurableCapPassed()
    {
        lock (_gate)
        {
            if (_released || _seatsClosed || _closed)
                return;
            _released = true;
        }
        _link.Counters.CountDurableCap();
        _link.Lines.Warn("durable-cap", $"Battle process: match {MatchId}: no Durable {_link.Times.DurableCap.TotalSeconds:0} s after " +
            "the arming; 64:02 goes, the result stays on its way to the town.");
        Release($"armed; no Durable within {_link.Times.DurableCap.TotalSeconds:0} s");
    }

    private void SettleCapPassed()
    {
        lock (_gate)
        {
            if (_armed is not null || _seatsClosed || _closed)
                return;
            _seatsClosed = true;
        }
        var open = Match.CloseSeatsRemote();
        _link.Counters.CountSettleCap();
        _link.Lines.Warn("settle-cap", $"Battle process: match {MatchId}: the town did not arm the Results within " +
            $"{_link.Times.SettleCap.TotalSeconds:0} s; {open.Count} seat(s) closed without 64:02; the result is kept and goes to " +
            "the town when it takes it.");
        CloseSeats(open, "its Results were not armed in time");
    }

    private void ReturnCapPassed()
    {
        lock (_gate)
        {
            if (!_returnCapDue || _closed)
                return;
            _returnCapDue = false;
        }
        var open = Match.OpenSeatsRemote();
        if (open.Count == 0)
            return;
        _link.Counters.CountReturnCap(open.Count);
        _link.Lines.Warn("return-cap", $"Battle process: match {MatchId}: {open.Count} seat(s) had no Results login " +
            $"{_link.Times.ReturnCap.TotalSeconds:0} s after the arming; closed.");
        CloseSeats(open, "no Results login in time");
    }

    private void Release(string why)
    {
        ArenaRemoteFinish finish;
        bool[] armed;
        lock (_gate)
        {
            finish = _finish!;
            armed = _armedSeats;
        }
        _link.Later(TimeSpan.Zero, () =>
        {
            var told = Match.ReleaseRemote(finish.Seats, armed, why);
            if (told >= 0)
                _link.Counters.CountReleased(told);
        }, $"the 64:02 of match {MatchId}");
    }

    public BattleRemoteSeat? SeatOf(int participant) => Seats.FirstOrDefault(seat => seat.Participant == participant);

    /// <summary>The stand-in's retirement: the seat's Battle bootstrap retires its source; the town retires the real one.</summary>
    public void Retire(BattleRemoteSeat seat)
    {
        lock (_gate)
        {
            seat.StandIn = null;
            seat.Retired = true;
        }
        var message = new RetireSourceMessage(GameEpoch, seat.AccountId, seat.CharacterId, RoomId, seat.Town.SourceConnectionId, Generation);
        _link.Sends.RetireSource(message, _link.Times.SeatLinger);
        _link.Counters.CountRetire();
    }

    /// <summary>The town's Game connection of the seat closed: its stand-in goes (the Battle login is then refused, as in town).</summary>
    public bool SourceClosed(BattleRemoteSeat seat)
    {
        IDisposable? standIn;
        lock (_gate)
        {
            standIn = seat.StandIn;
            seat.StandIn = null;
        }
        standIn?.Dispose();
        return standIn is not null;
    }

    /// <summary>
    /// The town's answer to RetireSource: mismatch closes the seat's Battle connection (another player holds that source).
    /// </summary>
    public void OnRetired(BattleRemoteSeat seat, RetiredMessage message)
    {
        if (message.Done)
            return;
        var word = message.Reason is LinkWords.Mismatch or LinkWords.Error or LinkWords.Gone or LinkWords.EpochGone
            ? message.Reason
            : OtherWord;
        _link.Lines.Warn("retired-" + word, $"Battle process: match {MatchId}: the town did not retire the source of " +
            $"p{seat.Participant} ({word})" + (message.Reason == LinkWords.Mismatch ? "; its Battle connection is closed." : "."));
        if (message.Reason != LinkWords.Mismatch)
            return;
        if (Match.ConnectionOfRemote(seat.Participant) is { } connection)
            _link.CloseSeat(connection, seat.CharacterId, MatchId, "its source Game connection belongs to another player");
    }

    /// <summary>The seat's player logged in to Results in town: its Battle connection closes now.</summary>
    public bool Returned(int accountId, int characterId)
    {
        var seat = Seats.FirstOrDefault(item => item.CharacterId == characterId && item.AccountId == accountId);
        if (seat is null || Match.ConnectionOfRemote(seat.Participant) is not { } connection)
            return false;
        _link.CloseSeat(connection, characterId, MatchId, $"character {characterId} returned to the Game server");
        return true;
    }

    private void CloseSeats(IReadOnlyList<(int Participant, long Connection)> open, string why)
    {
        foreach (var (participant, connection) in open)
            _link.CloseSeat(connection, SeatOf(participant)?.CharacterId ?? 0, MatchId, why);
    }

    /// <summary>The stand-ins still registered go (their 150 s are over); the copy of the launch goes with them.</summary>
    public void StandInsExpired()
    {
        var expired = new List<IDisposable>();
        lock (_gate)
            foreach (var seat in Seats)
                if (seat.StandIn is { } standIn)
                {
                    expired.Add(standIn);
                    seat.StandIn = null;
                }
        foreach (var standIn in expired)
            standIn.Dispose();
        ArenaProtocol.ForgetMirroredLaunch(RoomId, Generation, Players);
    }

    /// <summary>
    /// Revoke (or Supersedes): a match no player reached leaves at once (its leases and stand-ins, its registration, MatchClosed revoked).
    /// </summary>
    public void Revoke(string reason)
    {
        if (Match.AnySeatBoundRemote)
        {
            var withdrawn = 0;
            foreach (var seat in Seats)
                if (Match.ConnectionOfRemote(seat.Participant) is null && _link.Handoffs.TryRevoke(seat.CharacterId, Generation))
                    withdrawn++;
            _link.Lines.Warn("revoke-live", $"Battle process: match {MatchId} is revoked ({reason}) with a player in it; it plays on, " +
                $"{withdrawn} unused lease(s) withdrawn.");
            return;
        }
        Leave(LinkWords.Revoked, stop: true);
    }

    /// <summary>The match leaves the Battle process: its seats, stand-ins, leases and registration, then MatchClosed once.</summary>
    public void Leave(string reason, bool stop = false)
    {
        var standIns = new List<IDisposable>();
        bool hadResult;
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            hadResult = _finishSent;
            foreach (var seat in Seats)
                if (seat.StandIn is { } standIn)
                {
                    standIns.Add(standIn);
                    seat.StandIn = null;
                }
        }
        foreach (var standIn in standIns)
            standIn.Dispose();
        ArenaProtocol.ForgetMirroredLaunch(RoomId, Generation, Players);
        foreach (var seat in Seats)
            _link.Handoffs.TryRevoke(seat.CharacterId, Generation);
        if (stop)
            Match.StopRemote();
        else
            ArenaBattleRegistry.Remove(Match);
        CloseSeats(Match.OpenSeatsRemote(), "the match left the Battle process");
        _link.Forget(this);
        var word = reason == LinkWords.Linger && !hadResult ? LinkWords.Lost : reason;
        _link.Sends.MatchClosed(new MatchClosedMessage(MatchId, GameEpoch, _link.Sends.BattleEpoch, word), _link.Times.ClosedLife);
        _link.Counters.CountClosed();
        ConsoleLog.Info($"Battle process: match {MatchId} left the Battle process ({word}).");
    }
}
