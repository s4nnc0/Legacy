using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>One battle result handed to the queue (<c>testing.persistence: queued</c>).</summary>
internal sealed class PendingResult
{
    private readonly Action<BattleResultOutcome?> _onDurable;
    private readonly Lock _settling = new();
    private int _settled;
    private int _released;
    private int _calls;
    private BattleResultOutcome? _applied;

    public PendingResult(BattleResult result, Func<int, int> roll, Action<BattleResultOutcome?> onDurable)
    {
        Result = result;
        Roll = roll;
        _onDurable = onDurable;
        Characters = [.. BattleResults.CharactersOf(result)];
    }

    public BattleResult Result { get; }

    public Func<int, int> Roll { get; }

    /// <summary>Every participant and every owner of a worn copy, once each.</summary>
    public int[] Characters { get; }

    /// <summary>The <see cref="Stopwatch"/> time it was handed over.</summary>
    public long HandedAt { get; } = Stopwatch.GetTimestamp();

    /// <summary>Set once the storage holds the result or refused it for good.</summary>
    public ManualResetEventSlim Done { get; } = new(false);

    public bool IsSettled => Volatile.Read(ref _settled) != 0;

    public bool IsReleased => Volatile.Read(ref _released) != 0;

    public BattleResultOutcome? SettledOutcome { get; private set; }

    public bool WasRefused { get; private set; }

    /// <summary>Whether a storage call for this result is running (the writer's or a player's thread's).</summary>
    public bool InCall => Volatile.Read(ref _calls) > 0;

    /// <summary>The outcome of the call that applied the result (null: none known yet).</summary>
    public BattleResultOutcome? AppliedOutcome => Volatile.Read(ref _applied);

    /// <summary>A storage call for this result starts (<see cref="InCall"/>); <see cref="LeaveCall"/> follows it.</summary>
    public void EnterCall() => Interlocked.Increment(ref _calls);

    public void LeaveCall() => Interlocked.Decrement(ref _calls);

    /// <summary>Keeps <paramref name="outcome"/> when it is the one that applied the result (the first such one).</summary>
    public void NoteApplied(BattleResultOutcome outcome)
    {
        if (outcome.Applied)
            Interlocked.CompareExchange(ref _applied, outcome, null);
    }

    /// <summary>
    /// The storage holds the result (<paramref name="outcome"/>), or refused it for good (null): true for the first call only, which also
    /// keeps what it found.
    /// </summary>
    public bool Settle(BattleResultOutcome? outcome)
    {
        lock (_settling)
        {
            if (_settled != 0)
                return false;
            SettledOutcome = outcome;
            WasRefused = outcome is null;
            // What it found is written before the flag, so whoever sees the flag sees it.
            Volatile.Write(ref _settled, 1);
        }
        Done.Set();
        return true;
    }

    /// <summary>
    /// The battle's release with <paramref name="outcome"/> (null: the storage does not hold the result), the first call only.
    /// </summary>
    public bool Release(BattleResultOutcome? outcome)
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
            return false;
        try
        {
            _onDurable(outcome is null ? null : AppliedOutcome ?? outcome);
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Storage: the release of battle result {Result.ResultId} failed ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}).");
        }
        return true;
    }
}

internal sealed class ResultWriter
{
    /// <summary>The results the queue holds at most.</summary>
    public const int DefaultCapacity = 256;

    /// <summary>The name of the writer's thread.</summary>
    public const string ThreadName = "battle results";

    /// <summary>The name of the thread that applies the journal under journal (never the writer's).</summary>
    public const string ReplayThreadName = "battle results replay";

    public const int DefaultLateLimit = 1024;

    /// <summary>The pauses before the next attempt of a result after a transient error (the last one repeats).</summary>
    internal static readonly TimeSpan[] Backoff =
        [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    /// <summary>How often a result that is not committed yet is reported again.</summary>
    internal static readonly TimeSpan WatchdogEvery = TimeSpan.FromSeconds(10);

    /// <summary>The journal's side of the writer (<c>testing.persistence: journal</c>), set before its thread starts.</summary>
    internal sealed record JournalSide(ResultJournal Journal, Func<bool> BreakerOpen, Action<PendingResult[]> Journaled, Action Prune,
        TimeSpan PruneEvery);

    /// <summary>How often the replay thread prunes the keys of applied results.</summary>
    internal static readonly TimeSpan PruneEvery = TimeSpan.FromDays(1);

    /// <summary>How often results that are neither committed nor journaled are reported again.</summary>
    internal static readonly TimeSpan HeldErrorEvery = TimeSpan.FromSeconds(5);

    private readonly JournalSide? _journal;
    private volatile bool _spilling;
    private long _spilled;
    private long _replayed;

    // Under journal: the writer's wake-up (a late result, a replay done, the drain) and the replay thread's.
    private readonly ManualResetEventSlim _kick = new(false);
    private readonly ManualResetEventSlim _replayKick = new(false);
    private readonly ManualResetEventSlim _replayExited = new(true);

    // Under journal: the results that wait behind the queue (TryHoldLate), oldest first; the gate is held for an enqueue, a dequeue or the
    // drain's close, nothing else.
    private readonly Queue<PendingResult> _late = new();
    private readonly Lock _lateGate = new();
    private bool _lateClosed;
    private int _lateCount;

    // Whether the journal refused the writer's head (its results wait): a battle's thread then never journals past them.
    private volatile bool _holding;

    // The Stopwatch time before which the replay does not try the storage (a pause after the writer's own failed try).
    private long _replayNotBefore;

    private readonly Channel<PendingResult> _queue;
    private readonly ConcurrentDictionary<PendingResult, byte> _open = new();
    private readonly Func<PendingResult, BattleResultOutcome> _apply;
    private readonly Action<PendingResult, BattleResultOutcome> _applied;
    private readonly Action<PendingResult, Exception> _rejected;
    private readonly ManualResetEventSlim _exited = new(false);
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _sealed;
    private volatile bool _abandoned;
    private long _handed;
    private long _committed;
    private long _already;
    private long _retries;
    private long _heldMaxTicks;
    private readonly long[] _commits = new long[CommitSamples];
    private readonly Lock _sampling = new();
    private int _nextCommit;
    private int _commitCount;

    /// <summary>The last commits whose times the percentiles are taken from.</summary>
    private const int CommitSamples = 256;

    public ResultWriter(int capacity, Func<PendingResult, BattleResultOutcome> apply, Action<PendingResult, BattleResultOutcome> applied,
        Action<PendingResult, Exception> rejected, JournalSide? journal = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _apply = apply;
        _applied = applied;
        _rejected = rejected;
        _journal = journal;
        _queue = Channel.CreateBounded<PendingResult>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            // The waiting writer is woken on the thread that hands a result over (no thread-pool work item).
            AllowSynchronousContinuations = true,
        });
        _thread = new Thread(journal is null ? Pump : PumpJournaled) { IsBackground = true, Name = ThreadName };
        _thread.Start();
        if (journal is null)
            return;
        _replayExited.Reset();
        new Thread(Replay) { IsBackground = true, Name = ReplayThreadName }.Start();
    }

    public int Capacity { get; }

    /// <summary>Whether the queue is closed (the exit drain began): every result is written by its caller.</summary>
    public bool Sealed => _sealed;

    /// <summary>Under journal: results that wait behind the queue, their release held (<see cref="TryHoldLate"/>).</summary>
    public int Late => Volatile.Read(ref _lateCount);

    /// <summary>Under journal: the most results that wait behind the queue.</summary>
    internal int LateLimit { get; set; } = DefaultLateLimit;

    /// <summary>Under journal: whether the journal refused the writer's head, whose results wait.</summary>
    public bool Holding => _holding;

    /// <summary>Results handed over and not released yet (bounded by the capacity and the one being written).</summary>
    public int Open => _open.Count;

    public long Handed => Interlocked.Read(ref _handed);

    public long Committed => Interlocked.Read(ref _committed);

    /// <summary>Results the writer found the storage already held (a player's thread applied it, or a commit was unknown).</summary>
    public long Already => Interlocked.Read(ref _already);

    public long Retries => Interlocked.Read(ref _retries);

    /// <summary>The longest time from a hand-over to its release, in milliseconds.</summary>
    public long HeldMaxMilliseconds => (long)Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _heldMaxTicks)).TotalMilliseconds;

    /// <summary>The age of the oldest result not released yet, in milliseconds (0: none).</summary>
    public long OldestMilliseconds
    {
        get
        {
            var oldest = long.MaxValue;
            foreach (var pending in _open.Keys)
                oldest = Math.Min(oldest, pending.HandedAt);
            return oldest == long.MaxValue ? 0 : (long)Stopwatch.GetElapsedTime(oldest).TotalMilliseconds;
        }
    }

    /// <summary>
    /// Offers <paramref name="pending"/> to the queue without waiting: false when it is full or closed, or (under journal) while results
    /// wait behind it, which go first.
    /// </summary>
    public bool TryHand(PendingResult pending)
    {
        if (_sealed || Volatile.Read(ref _lateCount) > 0)
            return false;
        _open[pending] = 0;
        if (_queue.Writer.TryWrite(pending))
        {
            Interlocked.Increment(ref _handed);
            return true;
        }
        _open.TryRemove(pending, out _);
        return false;
    }

    /// <summary>Under journal, a result that neither the queue nor the journal took.</summary>
    public bool TryHoldLate(PendingResult pending)
    {
        lock (_lateGate)
        {
            if (_lateClosed || _sealed || _late.Count >= LateLimit)
                return false;
            _open[pending] = 0;
            _late.Enqueue(pending);
            Volatile.Write(ref _lateCount, _late.Count);
        }
        _kick.Set();
        return true;
    }

    /// <summary>Under journal: a battle's thread put a result in the journal; the replay thread looks at it.</summary>
    public void JournalGrew() => _replayKick.Set();

    /// <summary>A release outside the writer (a player's thread, the drain): the result is no longer open.</summary>
    public void Released(PendingResult pending)
    {
        NoteHeld(pending);
        _open.TryRemove(pending, out _);
    }

    /// <summary>Waits until every result handed over so far is released.</summary>
    public bool Flush(TimeSpan timeout) => SpinWait.SpinUntil(() => _open.IsEmpty, timeout);

    public (int Released, PendingResult[] Left) Drain(TimeSpan budget, TimeSpan grace)
    {
        var before = _open.Count;
        _sealed = true;
        _queue.Writer.TryComplete();
        _kick.Set();
        _replayKick.Set();
        if (!WaitForThreads(budget))
        {
            _abandoned = true;
            _wake.Set();
            _kick.Set();
            _replayKick.Set();
            WaitForThreads(grace);
        }
        lock (_lateGate)
            _lateClosed = true;
        var left = _open.Keys.Where(pending => !pending.IsReleased).OrderBy(pending => pending.HandedAt).ToArray();
        return (Math.Max(0, before - left.Length), left);
    }

    /// <summary>Whether the writer's thread (and under journal the replay thread) ended within <paramref name="time"/>.</summary>
    private bool WaitForThreads(TimeSpan time)
    {
        var started = Stopwatch.GetTimestamp();
        if (!_exited.Wait(time))
            return false;
        var rest = time - Stopwatch.GetElapsedTime(started);
        return _replayExited.Wait(rest > TimeSpan.Zero ? rest : TimeSpan.Zero);
    }

    /// <summary>Whether the writer's thread (and under journal the replay thread) has ended (after <see cref="Drain"/>).</summary>
    public bool Exited => _exited.IsSet && _replayExited.IsSet;

    /// <summary>Whether the results go to the journal (under journal).</summary>
    public bool Spilling => _spilling;

    /// <summary>Results the writer put in the journal.</summary>
    public long Spilled => Interlocked.Read(ref _spilled);

    /// <summary>Results the writer applied from the journal.</summary>
    public long Replayed => Interlocked.Read(ref _replayed);

    /// <summary>The writer under journal: the same queue, in order, with two modes.</summary>
    private void PumpJournaled()
    {
        var side = _journal!;
        var journal = side.Journal;
        var reader = _queue.Reader;
        var head = new List<PendingResult>(ResultJournal.GroupLimit);
        Task<bool>? waiting = null;
        long holdUntil = 0, holdWarned = 0;
        try
        {
            while (!_abandoned)
            {
                _kick.Reset();
                while (head.Count < ResultJournal.GroupLimit && reader.TryRead(out var next))
                    head.Add(next);
                if (head.Count < ResultJournal.GroupLimit)
                    TakeLate(head);
                for (var index = 0; index < head.Count;)
                {
                    if (!head[index].IsSettled)
                    {
                        index++;
                        continue;
                    }
                    Settled(head[index]);
                    head.RemoveAt(index);
                }
                if (head.Count == 0)
                    _holding = false;
                if (head.Count == 0 && reader.Completion.IsCompleted && Late == 0)
                    break;
                if (journal.Depth == 0 && (head.Count == 0 || !_spilling && !side.BreakerOpen()))
                {
                    if (_spilling)
                    {
                        _spilling = false;
                        holdUntil = 0;
                        journal.Compact();
                        ConsoleLog.Info($"Storage: journal empty; battle results are committed directly again ({Committed} committed, " +
                            $"{Spilled} journaled, {Replayed} applied from the journal).");
                    }
                    if (head.Count == 0)
                    {
                        WaitForWork(ref waiting, TimeSpan.FromSeconds(1));
                        continue;
                    }
                    if (WriteDirect(head[0]))
                        head.RemoveAt(0);
                    else
                    {
                        _spilling = true;
                        // The replay tries the storage again a pause after this failed try ended, not at once.
                        Volatile.Write(ref _replayNotBefore, Stopwatch.GetTimestamp() + Ticks(ResultJournal.ReplayBackoff[0]));
                    }
                    continue;
                }
                _spilling = true;
                if (head.Count > 0 && Stopwatch.GetTimestamp() >= holdUntil)
                {
                    var room = journal.Limit - journal.Depth;
                    var group = room >= head.Count ? head.ToArray() : head.GetRange(0, Math.Max(1, room)).ToArray();
                    if (journal.TryAppend(group, out var refusal))
                    {
                        head.RemoveRange(0, group.Length);
                        _holding = false;
                        holdUntil = 0;
                        Interlocked.Add(ref _spilled, group.Length);
                        side.Journaled(group);
                        _replayKick.Set();
                        continue;
                    }
                    _holding = true;
                    var now = Stopwatch.GetTimestamp();
                    if (holdWarned == 0 || Stopwatch.GetElapsedTime(holdWarned, now) >= HeldErrorEvery)
                    {
                        holdWarned = now;
                        var late = Late;
                        ConsoleLog.Error($"Storage: {head.Count} battle result(s) are neither committed nor journaled ({refusal}); " +
                            "their 64:02 waits, trying again every second" +
                            (late == 0 ? "." : $"; {late} more wait behind the queue, their 64:02 too."));
                    }
                    // With nothing older in the journal the storage may take the head itself, once it answers again.
                    if (journal.Depth == 0 && !side.BreakerOpen() && WriteDirect(head[0], quiet: true))
                    {
                        head.RemoveAt(0);
                        holdUntil = 0;
                        continue;
                    }
                    // A second after this try ended (its storage call may have taken seconds), not after it began.
                    holdUntil = Stopwatch.GetTimestamp() + Ticks(TimeSpan.FromSeconds(1));
                    continue;
                }
                // Nothing is due: wait for a new result, or for the head's next try.
                if (head.Count == 0)
                    WaitForWork(ref waiting, TimeSpan.FromSeconds(1));
                else
                {
                    var timeout = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), holdUntil);
                    _kick.Wait(timeout > TimeSpan.Zero ? timeout : TimeSpan.Zero);
                }
            }
        }
        finally
        {
            _exited.Set();
        }
    }

    /// <summary>The writer: the results waiting behind the queue fill <paramref name="head"/> up to a group, oldest first.</summary>
    private void TakeLate(List<PendingResult> head)
    {
        if (Volatile.Read(ref _lateCount) == 0)
            return;
        lock (_lateGate)
        {
            while (head.Count < ResultJournal.GroupLimit && _late.TryDequeue(out var pending))
                head.Add(pending);
            Volatile.Write(ref _lateCount, _late.Count);
        }
    }

    /// <summary>
    /// The journal's replay under journal, on the thread "battle results replay" (never the writer's, so a storage call that hangs here
    /// holds no result the writer could journal).
    /// </summary>
    private void Replay()
    {
        var side = _journal!;
        var journal = side.Journal;
        long replayAt = 0, warned = 0;
        var failures = 0;
        var pruned = Stopwatch.GetTimestamp();
        try
        {
            while (!_sealed && !_abandoned)
            {
                _replayKick.Reset();
                var now = Stopwatch.GetTimestamp();
                if (journal.Oldest is not { } oldest)
                {
                    failures = 0;
                    replayAt = 0;
                    if (Stopwatch.GetElapsedTime(pruned, now) >= side.PruneEvery)
                    {
                        side.Prune();
                        pruned = Stopwatch.GetTimestamp();
                        continue;
                    }
                    _replayKick.Wait(TimeSpan.FromSeconds(1));
                    continue;
                }
                var due = Math.Max(replayAt, Volatile.Read(ref _replayNotBefore));
                if (now < due)
                {
                    _replayKick.Wait(Stopwatch.GetElapsedTime(now, due));
                    continue;
                }
                if (oldest.IsSettled)
                {
                    // A player's thread applied or refused it first: the storage's answer is known, only its done line is left.
                    journal.Done(oldest);
                    _kick.Set();
                    continue;
                }
                try
                {
                    BattleResultOutcome outcome;
                    oldest.EnterCall();
                    try
                    {
                        outcome = _apply(oldest);
                    }
                    finally
                    {
                        oldest.LeaveCall();
                    }
                    oldest.NoteApplied(outcome);
                    NoteCommit(Stopwatch.GetTimestamp() - now);
                    if (outcome.Applied)
                        Interlocked.Increment(ref _committed);
                    else
                        Interlocked.Increment(ref _already);
                    Interlocked.Increment(ref _replayed);
                    _applied(oldest, outcome);
                    journal.Done(oldest);
                    failures = 0;
                    replayAt = 0;
                    ConsoleLog.Info($"Storage: battle result {oldest.Result.ResultId} ({oldest.Result.Kind}) applied from the journal " +
                        $"({(outcome.Applied ? "committed" : "kept already")}; {journal.Depth} left).");
                }
                catch (Exception error) when (StorageBreaker.IsTransient(error))
                {
                    failures++;
                    Interlocked.Increment(ref _retries);
                    var pause = ResultJournal.ReplayBackoff[Math.Min(failures, ResultJournal.ReplayBackoff.Length) - 1];
                    var ended = Stopwatch.GetTimestamp();
                    replayAt = ended + Ticks(pause);
                    if (failures == 1 || Stopwatch.GetElapsedTime(warned, ended) >= WatchdogEvery)
                    {
                        warned = ended;
                        ConsoleLog.Warning(string.Create(CultureInfo.InvariantCulture,
                            $"Storage: the journal's oldest battle result {oldest.Result.ResultId} is not applied yet " +
                            $"({error.Message.Split('\n')[0].Trim()}; attempt {failures}, {journal.Depth} in the journal); " +
                            $"trying again in {pause.TotalSeconds:0} s."));
                    }
                }
                catch (Exception) when (_sealed || _abandoned)
                {
                    // The exit drain began during the call (its storage may be closing): the result stays for the next start.
                }
                catch (Exception error)
                {
                    _rejected(oldest, error);
                    journal.Done(oldest);
                }
                _kick.Set();
            }
        }
        finally
        {
            _replayExited.Set();
        }
    }

    /// <summary>Direct mode: <paramref name="pending"/> in the storage's transaction.</summary>
    private bool WriteDirect(PendingResult pending, bool quiet = false)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            BattleResultOutcome outcome;
            pending.EnterCall();
            try
            {
                outcome = _apply(pending);
            }
            finally
            {
                pending.LeaveCall();
            }
            pending.NoteApplied(outcome);
            NoteCommit(Stopwatch.GetTimestamp() - started);
            if (outcome.Applied)
                Interlocked.Increment(ref _committed);
            else
                Interlocked.Increment(ref _already);
            _applied(pending, outcome);
        }
        catch (Exception error) when (StorageBreaker.IsTransient(error))
        {
            Interlocked.Increment(ref _retries);
            if (!quiet)
                ConsoleLog.Warning($"Arena match {pending.Result.ResultId}: records are not committed ({error.Message.Split('\n')[0].Trim()}); " +
                    "the result goes to the journal and its 64:02 leaves after the journal's fsync.");
            return false;
        }
        catch (Exception error)
        {
            _rejected(pending, error);
        }
        if (pending.IsReleased)
            Released(pending);
        return true;
    }

    /// <summary>A result a player's thread applied or refused first: the storage holds it, or its refusal releases it.</summary>
    private void Settled(PendingResult pending)
    {
        if (!pending.WasRefused)
            _applied(pending, pending.SettledOutcome!);
        if (pending.IsReleased)
            Released(pending);
    }

    /// <summary>
    /// The writer under journal: waits at most <paramref name="timeout"/> for the queue to hold a result (or to be closed), or for a kick
    /// (a result behind the queue, a replay done, the drain).
    /// </summary>
    private void WaitForWork(ref Task<bool>? waiting, TimeSpan timeout)
    {
        if (waiting is null)
        {
            waiting = _queue.Reader.WaitToReadAsync().AsTask();
            waiting.ContinueWith(static (_, kick) => ((ManualResetEventSlim)kick!).Set(), _kick, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        if (!waiting.IsCompleted)
            _kick.Wait(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        if (waiting.IsCompleted)
            waiting = null;
    }

    private static long Ticks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    private void Pump()
    {
        try
        {
            var reader = _queue.Reader;
            while (!_abandoned)
            {
                if (reader.TryRead(out var pending))
                {
                    Write(pending);
                    continue;
                }
                if (!reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                    break;
            }
        }
        finally
        {
            _exited.Set();
        }
    }

    private void Write(PendingResult pending)
    {
        var failures = 0;
        var warned = 0L;
        while (!pending.IsReleased)
        {
            // A player's thread applied or refused it first (help-along): the storage holds it, and its release is on its way or it is this
            // one's.
            if (pending.IsSettled)
            {
                if (!pending.WasRefused)
                    _applied(pending, pending.SettledOutcome!);
                break;
            }
            try
            {
                var started = Stopwatch.GetTimestamp();
                BattleResultOutcome outcome;
                pending.EnterCall();
                try
                {
                    outcome = _apply(pending);
                }
                finally
                {
                    pending.LeaveCall();
                }
                pending.NoteApplied(outcome);
                NoteCommit(Stopwatch.GetTimestamp() - started);
                if (outcome.Applied)
                    Interlocked.Increment(ref _committed);
                else
                    Interlocked.Increment(ref _already);
                // Applied by a player's thread while this call ran: the release reports that call's outcome.
                _applied(pending, outcome);
                break;
            }
            catch (Exception error) when (StorageBreaker.IsTransient(error))
            {
                failures++;
                Interlocked.Increment(ref _retries);
                var now = Stopwatch.GetTimestamp();
                var age = Stopwatch.GetElapsedTime(pending.HandedAt);
                var pause = Backoff[Math.Min(failures, Backoff.Length) - 1];
                if (failures == 1 || Stopwatch.GetElapsedTime(warned, now) >= WatchdogEvery)
                {
                    warned = now;
                    ConsoleLog.Warning(string.Create(CultureInfo.InvariantCulture,
                        $"Arena match {pending.Result.ResultId}: records are not committed yet ({error.Message.Split('\n')[0].Trim()}; " +
                        $"attempt {failures}, {age.TotalSeconds:0.0} s since the end, {_open.Count} result(s) waiting); 64:02 waits, " +
                        $"trying again in {pause.TotalSeconds:0.##} s."));
                }
                if (_abandoned || _wake.Wait(pause))
                    return;
            }
            catch (Exception error)
            {
                _rejected(pending, error);
                break;
            }
        }
        // A result another thread refused stays open until that thread's release.
        if (pending.IsReleased)
            Released(pending);
    }

    /// <summary>The p50 and p99 of the last commits' storage calls, in milliseconds (0 and 0 before the first).</summary>
    public (double P50, double P99) CommitMilliseconds
    {
        get
        {
            long[] samples;
            lock (_sampling)
                samples = _commits[.._commitCount];
            if (samples.Length == 0)
                return (0, 0);
            Array.Sort(samples);
            double At(double share) => Stopwatch.GetElapsedTime(0, samples[Math.Min(samples.Length - 1, (int)(share * samples.Length))]).TotalMilliseconds;
            return (At(0.50), At(0.99));
        }
    }

    private void NoteCommit(long ticks)
    {
        lock (_sampling)
        {
            _commits[_nextCommit] = ticks;
            _nextCommit = (_nextCommit + 1) % CommitSamples;
            _commitCount = Math.Min(_commitCount + 1, CommitSamples);
        }
    }

    private void NoteHeld(PendingResult pending)
    {
        var held = Stopwatch.GetTimestamp() - pending.HandedAt;
        var seen = Interlocked.Read(ref _heldMaxTicks);
        while (held > seen)
        {
            var found = Interlocked.CompareExchange(ref _heldMaxTicks, held, seen);
            if (found == seen)
                break;
            seen = found;
        }
    }
}
