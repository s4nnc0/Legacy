using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The battle results.</summary>
public sealed partial class PersistenceGateway : IBattleResultGateway
{
    /// <summary>The start of a result's line written whole to stderr (the same line under merged).</summary>
    internal const string RejectedPrefix = "persistence-rejected ";

    /// <summary>How long the exit drain waits for the writer to release what it holds.</summary>
    internal static readonly TimeSpan DrainBudget = TimeSpan.FromSeconds(8);

    /// <summary>How long the exit drain waits after its budget for a storage call in progress to end.</summary>
    internal static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(2);

    /// <summary>How long a second drain waits, past the first one's budget and grace, for its journal and stderr lines.</summary>
    internal static readonly TimeSpan DrainTail = TimeSpan.FromSeconds(2);

    /// <summary>The most characters waiting to be read into the read model again after their results (the rest is skipped).</summary>
    internal const int RefillLimit = 1024;

    private static int s_exitDrains;

    private readonly System.Collections.Concurrent.ConcurrentQueue<(int AccountId, int CharacterId)> _refills = new();
    private int _refillsWaiting;
    private int _refilling;
    private ResultWriter? _queue;
    private CharacterBarrier? _barrier;
    private EventHandler? _exitDrain;
    private long _helps;
    private long _staleServed;
    private long _rejected;
    private long _inline;
    private int _drained;
    private readonly ManualResetEventSlim _drainDone = new(false);

    /// <summary>Hook: where a refused or left result's line goes (null: stderr).</summary>
    internal static TextWriter? RejectedOutput { get; set; }

    /// <summary>The queue of the battle results (under queued).</summary>
    internal ResultWriter? Queue => _queue;

    /// <summary>The character barrier (under queued).</summary>
    internal CharacterBarrier? Waiting => _barrier;

    /// <summary>Results a player's thread applied before its own call.</summary>
    internal long Helps => Interlocked.Read(ref _helps);

    /// <summary>Launches that read a loadout while a result of their players was not committed.</summary>
    internal long StaleServed => Interlocked.Read(ref _staleServed);

    internal long Rejected => Interlocked.Read(ref _rejected);

    /// <summary>Results written by the battle's thread because the queue was full or closed.</summary>
    internal long Inline => Interlocked.Read(ref _inline);

    /// <summary>Whether a thread-pool item reads characters into the read model again.</summary>
    internal bool Refilling => Volatile.Read(ref _refilling) != 0;

    /// <summary>The storage's one transaction for a finished battle, as a write of a battle's end.</summary>
    public BattleResultOutcome ApplyBattleResult(BattleResult result, Func<int, int> roll)
    {
        try
        {
            return _results.ApplyBattleResult(result, roll);
        }
        finally
        {
            foreach (var characterId in BattleResults.CharactersOf(result))
                Drop(characterId);
        }
    }

    public void Submit(BattleResult result, Func<int, int> roll, Action<BattleResultOutcome?> onDurable)
    {
        ArgumentNullException.ThrowIfNull(onDurable);
        BattleResults.ArenaReceiptOf(result, roll);
        var pending = new PendingResult(result, roll, onDurable);
        if (_queue is { } queue && _barrier is { } barrier)
        {
            barrier.Add(pending);
            if (queue.TryHand(pending))
                return;
            // Under journal the battle's thread puts it in the journal instead; it stays in the barrier until applied.
            if (JournalHere(pending, out var refusal))
                return;
            // Under journal, with the journal refusing it too: it waits behind the queue, never written here.
            if (_journal is not null)
            {
                HoldLate(queue, pending, refusal);
                return;
            }
            barrier.Remove(pending);
        }
        WriteHere(pending);
    }

    public bool Settle(IReadOnlyCollection<int> characterIds, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        if (_barrier is not { } barrier)
            return true;
        var started = Stopwatch.GetTimestamp();
        foreach (var characterId in characterIds)
        {
            foreach (var pending in barrier.Of(characterId))
            {
                if (pending.Result.Kind == BattleResultKind.Campaign)
                    continue;
                var left = budget - Stopwatch.GetElapsedTime(started);
                if (pending.Done.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero))
                    continue;
                Interlocked.Increment(ref _staleServed);
                ConsoleLog.Warning(string.Create(CultureInfo.InvariantCulture,
                    $"Storage: a launch reads the last committed loadout of character {characterId}: its battle result " +
                    $"{pending.Result.ResultId} is not committed after {budget.TotalSeconds:0.#} s (stale served {StaleServed})."));
                return false;
            }
        }
        return true;
    }

    /// <summary>Waits until every result handed over so far is released; true without a queue.</summary>
    internal bool Flush(TimeSpan timeout) => _queue?.Flush(timeout) ?? true;

    /// <summary>
    /// Before a call that writes or decides on <paramref name="characterId"/>: that character's results still in the barrier are applied on
    /// this thread, oldest first.
    /// </summary>
    private PostgresGameRepository.RequestTime Barrier(int characterId)
    {
        if (_barrier is not { } barrier || !barrier.Holds(characterId))
            return default;
        var request = default(PostgresGameRepository.RequestTime);
        try
        {
            foreach (var pending in barrier.Of(characterId))
            {
                if (pending.IsSettled)
                    continue;
                _breaker?.ThrowIfRefusing();
                var postgres = _inner as PostgresGameRepository;
                if (postgres is not null && !request.Started)
                    request = postgres.StartRequest();
                BattleResultOutcome outcome;
                pending.EnterCall();
                try
                {
                    outcome = postgres is not null
                        ? postgres.ForPlayer(() => _results.ApplyBattleResult(pending.Result, pending.Roll))
                        : _results.ApplyBattleResult(pending.Result, pending.Roll);
                }
                catch (Exception error) when (StorageBreaker.IsTransient(error))
                {
                    throw error as IOException ?? new IOException(
                        $"Storage: the battle result {pending.Result.ResultId} of character {characterId} could not be applied first " +
                        $"({error.GetType().Name}: {FirstLine(error)}).", error);
                }
                catch (Exception error)
                {
                    Interlocked.Increment(ref _helps);
                    if (Refuse(pending, error, $" (found by a call of character {characterId})"))
                        ReleaseLater(pending, null);
                    continue;
                }
                finally
                {
                    pending.LeaveCall();
                }
                Interlocked.Increment(ref _helps);
                pending.NoteApplied(outcome);
                // The storage holds it now, whoever committed it.
                if (Hold(pending, outcome) || !pending.WasRefused)
                    ReleaseLater(pending, outcome);
            }
        }
        catch
        {
            request.Dispose();
            throw;
        }
        return request;
    }

    /// <summary>A release found by a player's thread runs on the thread pool, never on the caller's thread.</summary>
    private void ReleaseLater(PendingResult pending, BattleResultOutcome? outcome) =>
        ThreadPool.UnsafeQueueUserWorkItem(static item => Release(item.Gateway, item.Pending, item.Outcome),
            (Gateway: this, Pending: pending, Outcome: outcome), preferLocal: false);

    /// <summary>The writer's storage call for <paramref name="pending"/>.</summary>
    private BattleResultOutcome WriteOnQueue(PendingResult pending) => _results.ApplyBattleResult(pending.Result, pending.Roll);

    /// <summary>The writer: the storage holds the result.</summary>
    private void Written(PendingResult pending, BattleResultOutcome outcome)
    {
        if (Hold(pending, outcome) || !pending.WasRefused)
            Release(this, pending, outcome);
        Refill(pending);
    }

    /// <summary>
    /// The storage holds <paramref name="pending"/>: its characters are dropped, then the barrier lets them go; true for the first one to
    /// get there.
    /// </summary>
    private bool Hold(PendingResult pending, BattleResultOutcome outcome)
    {
        foreach (var characterId in pending.Characters)
            Drop(characterId);
        _barrier?.Remove(pending);
        return pending.Settle(outcome);
    }

    private static void Release(PersistenceGateway gateway, PendingResult pending, BattleResultOutcome? outcome)
    {
        if (pending.Release(outcome))
            gateway._queue?.Released(pending);
    }

    /// <summary>
    /// Under cache, after the release: every participant and owner of a worn copy waits to be read into the read model again, on the thread
    /// pool (see <see cref="RefillWaiting"/>).
    /// </summary>
    private void Refill(PendingResult pending)
    {
        if (_records is null || _breaker?.IsOpen == true)
            return;
        var people = (pending.Result.Receipt?.Participants ?? []).Select(item => (item.AccountId, item.CharacterId))
            .Concat(pending.Result.Wear.Select(entry => (entry.AccountId, entry.CharacterId))).Distinct();
        foreach (var person in people)
        {
            if (Interlocked.Increment(ref _refillsWaiting) > RefillLimit)
            {
                Interlocked.Decrement(ref _refillsWaiting);
                break;
            }
            _refills.Enqueue(person);
        }
        if (Interlocked.CompareExchange(ref _refilling, 1, 0) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static gateway => gateway.RefillWaiting(), this, preferLocal: false);
    }

    /// <summary>One thread-pool item at a time reads the characters waiting into the read model, oldest first.</summary>
    private void RefillWaiting()
    {
        while (true)
        {
            while (_refills.TryDequeue(out var person))
            {
                Interlocked.Decrement(ref _refillsWaiting);
                if (_records is not { } records || _breaker?.IsOpen == true)
                    continue;
                try
                {
                    records.Get(person.AccountId, person.CharacterId);
                }
                catch (Exception)
                {
                    while (_refills.TryDequeue(out _))
                        Interlocked.Decrement(ref _refillsWaiting);
                }
            }
            Volatile.Write(ref _refilling, 0);
            // A character queued after the last read and before the flag was cleared is read by this item still.
            if (_refills.IsEmpty || Interlocked.CompareExchange(ref _refilling, 1, 0) != 0)
                return;
        }
    }

    /// <summary>
    /// The writer's refusal of <paramref name="pending"/> (an error that is not transient): the result written whole, an error line, the
    /// barrier cleared, the release with no outcome.
    /// </summary>
    private void Refused(PendingResult pending, Exception error)
    {
        if (Refuse(pending, error, ""))
            Release(this, pending, null);
    }

    /// <summary>
    /// The refusal itself, decided first (<see cref="PendingResult.Settle"/> with no outcome): the result written whole, an error line, the
    /// barrier cleared; the caller then releases.
    /// </summary>
    private bool Refuse(PendingResult pending, Exception error, string where)
    {
        if (!pending.Settle(null))
            return false;
        var place = WriteRejected(pending.Result, error);
        Interlocked.Increment(ref _rejected);
        ConsoleLog.Error($"Arena match {pending.Result.ResultId}: records were not saved ({error.GetType().Name}): {FirstLine(error)}; " +
            $"the result is written whole to {place}{where}, and " +
            (pending.IsReleased ? "its 64:02 left when the journal held it." : "64:02 goes out."));
        _barrier?.Remove(pending);
        return true;
    }

    /// <summary>
    /// The battle's thread writes the result itself (the queue full or closed, or no queue): as under merged, at most 3 attempts within 12
    /// s.
    /// </summary>
    private void WriteHere(PendingResult pending)
    {
        Interlocked.Increment(ref _inline);
        var id = pending.Result.ResultId;
        BattleResultOutcome outcome;
        try
        {
            outcome = Battle.ArenaMatch.ApplyPatiently(_results, pending.Result, pending.Roll, (attempt, error) =>
                ConsoleLog.Warning($"Arena match {id}: records were not saved on attempt {attempt} of {Battle.ArenaMatch.ResultAttempts} " +
                    $"({FirstLine(error)}); trying again."));
        }
        catch (Exception error)
        {
            WriteRejected(pending.Result, error);
            Interlocked.Increment(ref _rejected);
            if (StorageBreaker.IsTransient(error))
                ConsoleLog.Warning($"Arena match {id}: records were not saved: {FirstLine(error)}");
            else
                ConsoleLog.Error($"Arena match {id}: records were not saved ({error.GetType().Name}): {FirstLine(error)}");
            pending.Settle(null);
            pending.Release(null);
            return;
        }
        foreach (var characterId in pending.Characters)
            Drop(characterId);
        pending.Settle(outcome);
        pending.Release(outcome);
    }

    /// <summary>The whole result as one line, written and flushed before this returns; where it went.</summary>
    private static string WriteRejected(BattleResult result)
    {
        var output = RejectedOutput ?? Console.Error;
        try
        {
            output.WriteLine(RejectedPrefix + JsonSerializer.Serialize(result));
            output.Flush();
            return "stderr as one 'persistence-rejected' JSON line";
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            return $"nowhere: stderr failed ({exception.GetType().Name})";
        }
    }

    internal (int Drained, int Left) DrainAtExit() => Drain(DrainBudget, DrainGrace);

    internal (int Drained, int Left) Drain(TimeSpan budget, TimeSpan grace, bool quietWhenEmpty = false)
    {
        if (_queue is not { } queue)
            return (0, 0);
        if (Interlocked.Exchange(ref _drained, 1) != 0)
        {
            _drainDone.Wait(budget + grace + DrainTail);
            return (0, 0);
        }
        try
        {
            return DrainOnce(queue, budget, grace, quietWhenEmpty);
        }
        finally
        {
            _drainDone.Set();
        }
    }

    private (int Drained, int Left) DrainOnce(ResultWriter queue, TimeSpan budget, TimeSpan grace, bool quietWhenEmpty)
    {
        var (drained, notReleased) = queue.Drain(budget, grace);
        var left = 0;
        var rest = new List<PendingResult>();
        foreach (var pending in notReleased)
        {
            if (pending.IsSettled)
            {
                // Applied by a player's thread whose release has not run yet: the storage holds it, so it is released now.
                if (!pending.WasRefused)
                    Release(this, pending, pending.SettledOutcome);
                drained++;
                continue;
            }
            rest.Add(pending);
        }
        // Under journal what the writer did not release goes to the journal (durable, released); the rest as without it.
        var journaled = JournalLeft(rest);
        foreach (var pending in rest)
        {
            left++;
            var place = WriteRejected(pending.Result, null);
            ConsoleLog.Error(pending.InCall
                ? $"Arena match {pending.Result.ResultId}: the storage call of its records was still running at the exit, so " +
                  $"whether they were committed is unknown; the result is written whole to {place}, and its 64:02 never left."
                : $"Arena match {pending.Result.ResultId}: records were not committed before the exit; the result is written " +
                  $"whole to {place}, and its 64:02 never left.");
        }
        if (_journal is { } journal)
        {
            if (!quietWhenEmpty || drained + journaled + left > 0 || journal.Depth > 0)
                ConsoleLog.Info($"Storage: battle results drained {drained}, journaled {journaled}, left {left} (testing.persistence " +
                    $"{Names(Rule)}); {(journal.Depth == 0 ? "journal empty" : $"journal {journal.Depth} left in {journal.Path}, applied at the next start")}.");
        }
        else if (!quietWhenEmpty || drained + left > 0)
            ConsoleLog.Info($"Storage: battle results drained {drained}, left {left} (testing.persistence {Names(Rule)}).");
        return (drained, left);
    }

    /// <summary>Under queued: the barrier, the writer and the exit drain (from the constructor).</summary>
    private void StartQueue(int capacity)
    {
        _barrier = new CharacterBarrier();
        _queue = new ResultWriter(capacity, WriteOnQueue, Written, Refused, JournalSideOf(_barrier));
        _exitDrain = (_, _) =>
        {
            try
            {
                DrainAtExit();
            }
            catch (Exception exception)
            {
                // The exit goes on; what is left is said on stderr, never through the queued log.
                try
                {
                    Console.Error.WriteLine($"persistence: the exit drain failed ({exception.GetType().Name}: {FirstLine(exception)}).");
                    Console.Error.Flush();
                }
                catch (Exception)
                {
                }
            }
        };
        AppDomain.CurrentDomain.ProcessExit += _exitDrain;
        Interlocked.Increment(ref s_exitDrains);
    }

    /// <summary>From <see cref="Dispose"/>: the queue drained, the exit drain removed.</summary>
    private void StopQueue()
    {
        if (_queue is null)
            return;
        Drain(DrainBudget, DrainGrace, quietWhenEmpty: true);
        if (Interlocked.Exchange(ref _exitDrain, null) is { } handler)
        {
            AppDomain.CurrentDomain.ProcessExit -= handler;
            Interlocked.Decrement(ref s_exitDrains);
        }
    }

    /// <summary>The queue's part of the "Storage:" line (empty without a queue).</summary>
    private string QueueLine()
    {
        if (_queue is not { } queue)
            return "";
        var (p50, p99) = queue.CommitMilliseconds;
        return string.Create(CultureInfo.InvariantCulture,
            $"; results open {queue.Open} oldest {queue.OldestMilliseconds} ms handed {queue.Handed} committed {queue.Committed} " +
            $"already {queue.Already} commit p50 {p50:0.0} p99 {p99:0.0} ms retries {queue.Retries} inline {Inline} help-along {Helps} " +
            $"stale-served {StaleServed} rejected {Rejected} held max {queue.HeldMaxMilliseconds} ms barrier {_barrier?.Characters ?? 0}") +
            JournalLine();
    }

    /// <summary>The "Storage:" line as the health thread writes it now.</summary>
    internal string MetricsLine() => _metrics.Line(_records, _writer, _bypass, _breaker, QueueLine());

    private static string FirstLine(Exception exception) => exception.Message.Split('\n')[0].Trim();
}
