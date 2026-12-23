using System.Diagnostics;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The battle-result journal of <c>testing.persistence: journal</c>.</summary>
public sealed partial class PersistenceGateway
{
    /// <summary>
    /// Where and how the layer opens a journal (null: it does not look for one), and how often the replay thread prunes the keys of applied
    /// results.
    /// </summary>
    internal sealed record JournalPlace(string Directory, bool Required, int Limit, TimeSpan PruneEvery);

    private ResultJournal? _journal;
    private IResultJournalStorage? _journalStorage;
    private GracefulStop? _stopEvent;
    private long _journaledHere;
    private long _replayedAtStart;
    private long _heldLate;
    private TimeSpan _journalPruneEvery = ResultWriter.PruneEvery;

    /// <summary>The journal (under journal).</summary>
    internal ResultJournal? Journal => _journal;

    /// <summary>The stop event's watcher (under queued, on Windows, in a server process).</summary>
    internal GracefulStop? StopEvent => _stopEvent;

    /// <summary>Results a battle's thread put in the journal because the queue did not take them.</summary>
    internal long JournaledHere => Interlocked.Read(ref _journaledHere);

    /// <summary>Results applied from the journal while the layer opened.</summary>
    internal long ReplayedAtStart => Interlocked.Read(ref _replayedAtStart);

    /// <summary>Results that waited behind the queue because neither the queue nor the journal took them.</summary>
    internal long HeldLate => Interlocked.Read(ref _heldLate);

    internal bool FlushJournal(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        if (!Flush(timeout))
            return false;
        if (_journal is not { } journal)
            return true;
        var left = timeout - clock.Elapsed;
        return SpinWait.SpinUntil(() => journal.Depth == 0 && _queue?.Spilling != true, left > TimeSpan.Zero ? left : TimeSpan.Zero);
    }

    /// <summary>From the constructor.</summary>
    private void OpenJournal(JournalPlace place)
    {
        if (_inner is not IResultJournalStorage storage)
        {
            if (place.Required)
                throw new InvalidDataException($"testing.persistence journal: the storage {_inner.GetType().Name} has no journal side; " +
                    "the server does not start.");
            return;
        }
        if (!place.Required)
        {
            ApplyLeftJournal(storage, place);
            return;
        }
        _journalPruneEvery = place.PruneEvery;
        var identity = AtStart(() => storage.JournalIdentity(create: true)) ??
                       throw new InvalidDataException("testing.persistence journal: the storage gave no identity; the server does not start.");
        storage.KeyedResults = true;
        _journalStorage = storage;
        try
        {
            var pruned = AtStart(() => storage.PruneAppliedResults(ResultJournal.AppliedRetention));
            var opening = ResultJournal.Open(place.Directory, identity, storage.JournalName, required: true, place.Limit, DateTimeOffset.UtcNow);
            _journal = opening.Journal!;
            var (replayed, refused, stopped) = Replay(_journal, " (from the journal, at the start)");
            if (_journal.Depth == 0)
                _journal.Compact();
            ConsoleLog.Info($"Storage: result journal {_journal.Path} for {storage.JournalName} (storage identity {identity:D}): " +
                $"{replayed} applied at the start, {refused} refused, {_journal.Depth} left{(stopped is null ? "" : $" ({stopped})")}" +
                $"{(opening.Cut > 0 ? $", a last group of {opening.Cut} bytes that never returned its fsync cut off" : "")}; " +
                $"{pruned} key(s) older than {ResultJournal.AppliedRetention.TotalDays:0} days pruned.");
            if (ResultJournal.UnderOneDrive(place.Directory))
                ConsoleLog.Warning($"Storage: the result journal {place.Directory} lies under OneDrive, whose sync and locks break " +
                    "the promise of its fsync; name testing.persistenceJournal outside OneDrive.");
        }
        catch
        {
            _journal?.Dispose();
            _journal = null;
            storage.KeyedResults = false;
            _journalStorage = null;
            throw;
        }
    }

    /// <summary>Without journal, with a journal directory named: the journal of this storage there, if one is left.</summary>
    private void ApplyLeftJournal(IResultJournalStorage storage, JournalPlace place)
    {
        var identity = AtStart(() => storage.JournalIdentity(create: false));
        if (identity is not { } named)
            return;
        var opening = ResultJournal.Open(place.Directory, named, storage.JournalName, required: false, place.Limit, DateTimeOffset.UtcNow);
        if (opening.Problem is { } problem)
        {
            ConsoleLog.Error($"Storage: {problem}; testing.persistence {Names(Rule)} has no journal, so the file is left as it is and " +
                "the start goes on (a start under journal refuses it).");
            return;
        }
        if (opening.Journal is not { } journal)
            return;
        using (journal)
        {
            if (journal.Depth == 0)
            {
                journal.Compact();
                return;
            }
            storage.KeyedResults = true;
            try
            {
                var (replayed, refused, stopped) = Replay(journal, " (a journal left by an earlier start)");
                if (journal.Depth == 0)
                    journal.Compact();
                var line = $"Storage: result journal {journal.Path} left by an earlier start: {replayed} applied, {refused} refused, " +
                    $"{journal.Depth} left{(stopped is null ? "" : $" ({stopped})")} (testing.persistence {Names(Rule)} has no journal; " +
                    "what is left waits for a start under journal).";
                if (journal.Depth == 0)
                    ConsoleLog.Info(line);
                else
                    ConsoleLog.Error(line);
            }
            finally
            {
                storage.KeyedResults = false;
            }
        }
    }

    /// <summary>
    /// The start's replay: every result of <paramref name="journal"/> not done, oldest first, on this thread; a transient error stops it
    /// (its error returned), a refusal for good is written whole and done.
    /// </summary>
    private (int Replayed, int Refused, string? Stopped) Replay(ResultJournal journal, string where)
    {
        var replayed = 0;
        var refused = 0;
        while (journal.Oldest is { } oldest)
        {
            try
            {
                var outcome = AtStart(() => _results.ApplyBattleResult(oldest.Result, oldest.Roll));
                oldest.NoteApplied(outcome);
                foreach (var characterId in oldest.Characters)
                    Drop(characterId);
                oldest.Settle(outcome);
                journal.Done(oldest);
                replayed++;
                Interlocked.Increment(ref _replayedAtStart);
            }
            catch (Exception error) when (StorageBreaker.IsTransient(error))
            {
                return (replayed, refused, $"stopped at {oldest.Result.ResultId}: {FirstLine(error)}");
            }
            catch (Exception error)
            {
                oldest.Settle(null);
                var place = WriteRejected(oldest.Result, error);
                Interlocked.Increment(ref _rejected);
                ConsoleLog.Error($"Storage: battle result {oldest.Result.ResultId} ({oldest.Result.Kind}) was not applied " +
                    $"({error.GetType().Name}): {FirstLine(error)}; it is written whole to {place}{where}.");
                journal.Done(oldest);
                refused++;
            }
        }
        return (replayed, refused, null);
    }

    /// <summary>
    /// Under journal, the barrier and the writer's side, from <see cref="StartQueue"/>: the results the start left in the journal name
    /// their characters to the barrier before the writer begins.
    /// </summary>
    private ResultWriter.JournalSide? JournalSideOf(CharacterBarrier barrier)
    {
        if (_journal is not { } journal)
            return null;
        foreach (var pending in journal.NotDone)
            barrier.Add(pending);
        return new ResultWriter.JournalSide(journal, () => _breaker?.IsOpen == true, Journaled, PruneKeys, _journalPruneEvery);
    }

    /// <summary>The release of a group the journal holds after its fsync; its characters stay in the barrier until applied.</summary>
    private void Journaled(PendingResult[] group)
    {
        foreach (var pending in group)
            Release(this, pending, BattleResults.Journaled);
    }

    /// <summary>The daily prune of the keys of applied results, on the replay thread (never the writer's).</summary>
    internal void PruneKeys()
    {
        if (_journalStorage is not { } storage)
            return;
        try
        {
            var pruned = storage is PostgresGameRepository postgres
                ? postgres.PruneAppliedResultsBriefly(ResultJournal.AppliedRetention)
                : storage.PruneAppliedResults(ResultJournal.AppliedRetention);
            ConsoleLog.Info($"Storage: {pruned} key(s) of battle results applied more than {ResultJournal.AppliedRetention.TotalDays:0} " +
                "days ago pruned.");
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Storage: the prune of the keys of applied battle results failed ({exception.GetType().Name}: " +
                $"{FirstLine(exception)}); it is tried again in a day.");
        }
    }

    /// <summary>
    /// A result the queue did not take, under journal: into the journal on this thread with its fsync, then released (true).
    /// </summary>
    private bool JournalHere(PendingResult pending, out string? refusal)
    {
        refusal = null;
        if (_journal is not { } journal)
            return false;
        if (_queue is { } waiting && (waiting.Holding || waiting.Late > 0))
        {
            refusal = waiting.Holding
                ? "the journal refused the writer's results, which go first"
                : $"{waiting.Late} result(s) wait behind the queue and go first";
            return false;
        }
        if (!journal.TryAppend([pending], out refusal))
            return false;
        Interlocked.Increment(ref _journaledHere);
        pending.Release(BattleResults.Journaled);
        _queue?.JournalGrew();
        ConsoleLog.Warning($"Arena match {pending.Result.ResultId}: the result queue is {(_queue?.Sealed == true ? "closed" : "full")}, " +
            "so the battle's thread put the result in the journal; its 64:02 leaves after the journal's fsync.");
        return true;
    }

    private void HoldLate(ResultWriter queue, PendingResult pending, string? refusal)
    {
        var id = pending.Result.ResultId;
        if (queue.TryHoldLate(pending))
        {
            Interlocked.Increment(ref _heldLate);
            ConsoleLog.Warning($"Arena match {id}: the result queue is full and the journal does not take the result ({refusal}); " +
                $"it waits behind the queue ({queue.Late} waiting) and its 64:02 waits until the journal or the storage holds it.");
            return;
        }
        _barrier?.Remove(pending);
        var place = WriteRejected(pending.Result, null);
        Interlocked.Increment(ref _rejected);
        ConsoleLog.Error($"Arena match {id}: records were not saved: the result queue is " +
            (queue.Sealed ? "closed for the exit" : $"full with {queue.LateLimit} result(s) waiting behind it") +
            $" and the journal does not take the result ({refusal}); the result is written whole to {place}, and its 64:02 never " +
            "leaves (the battle is not counted).");
    }

    /// <summary>
    /// The whole result of a refusal: under journal one line of the rejected file beside it, with one fsync, else (or when that file fails)
    /// one line on stderr.
    /// </summary>
    private string WriteRejected(BattleResult result, Exception? error)
    {
        if (_journal is { } journal)
        {
            try
            {
                return journal.WriteRejected(result, error is null ? "" : $"{error.GetType().Name}: {FirstLine(error)}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return WriteRejected(result) + $" (the rejected file failed: {exception.GetType().Name}: {FirstLine(exception)})";
            }
        }
        return WriteRejected(result);
    }

    /// <summary>The exit drain under journal: the results the writer did not release are put in the journal and released.</summary>
    private int JournalLeft(List<PendingResult> left)
    {
        if (_journal is not { } journal || left.Count == 0)
            return 0;
        if (!journal.TryAppend(left, out var refusal))
        {
            ConsoleLog.Error($"Storage: the {left.Count} battle result(s) left at the exit could not be journaled ({refusal}).");
            return 0;
        }
        foreach (var pending in left)
            Release(this, pending, BattleResults.Journaled);
        var journaled = left.Count;
        left.Clear();
        return journaled;
    }

    /// <summary>The journal's part of the "Storage:" line (empty without a journal).</summary>
    private string JournalLine()
    {
        if (_journal is not { } journal || _queue is not { } queue)
            return "";
        var depth = journal.Depth;
        return $" journal {(depth == 0 ? "empty" : $"{depth} left")} spilled {queue.Spilled + JournaledHere} replayed " +
            $"{queue.Replayed + ReplayedAtStart}{(queue.Late == 0 ? "" : $" late {queue.Late}")}{(journal.Broken is null ? "" : " BROKEN")}";
    }

    internal void WatchStop(string name, Action<int> exit)
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (_queue is null || _stopEvent is not null)
            return;
        _stopEvent = GracefulStop.Start(name, DrainAtExit, exit);
        ConsoleLog.Info($"Storage: the stop event {name} drains the battle results and ends the server " +
            "(set it to stop the process).");
        if (_stopEvent.Shared)
            ConsoleLog.Warning($"Storage: another process holds the stop event {name} already (another server on the same game " +
                "port); setting it stops both.");
    }

    /// <summary>From <see cref="Dispose"/>: the stop event's watcher ends, the journal closes, the keys go off.</summary>
    private void CloseJournal()
    {
        _stopEvent?.Dispose();
        if (_journal is { } journal)
        {
            if (journal.Depth == 0)
                journal.Compact();
            journal.Dispose();
        }
        if (_journalStorage is { } storage)
            storage.KeyedResults = false;
    }
}
