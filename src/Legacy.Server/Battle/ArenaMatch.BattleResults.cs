using System.Diagnostics;
using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle;

/// <summary><c>testing.persistence: merged</c>.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The most attempts of one battle result.</summary>
    internal const int ResultAttempts = 3;

    /// <summary>A new attempt of a battle result starts only within this time of the first one.</summary>
    internal static readonly TimeSpan ResultRetryWindow = TimeSpan.FromSeconds(12);

    /// <summary>The pause before the second and before the third attempt.</summary>
    private static readonly TimeSpan[] ResultPauses = [TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500)];

    internal static readonly TimeSpan ResultWaitLimit = TimeSpan.FromSeconds(40);

    /// <summary>The start of a rejected result's line on stderr.</summary>
    internal const string RejectedPrefix = PersistenceGateway.RejectedPrefix;

    private IBattleResultRepository? _results;
    private IBattleResultGateway? _resultQueue;
    private PreparedResult? _prepared;
    private HeldOutcome? _held;

    /// <summary>Hook: where a rejected result's line goes (null: stderr).</summary>
    internal static TextWriter? RejectedOutput { get; set; }

    internal Action? ResultPublished { get; set; }

    /// <summary>Hook: another thread of the match reaching the write once the match lock is released.</summary>
    internal void RecordFinishedMatchElsewhere() => RecordFinishedMatch();

    /// <summary>Hook (queued): runs on the thread that handed the result over, right after the queue took it.</summary>
    internal Action? ResultSubmitted { get; set; }

    private sealed class PreparedResult(BattleResult result, IBattleResultRepository storage, int owner)
    {
        private int _taken;

        public BattleResult Result { get; } = result;

        public IBattleResultRepository Storage { get; } = storage;

        /// <summary>The managed thread that ran <see cref="Finish"/> (its outbound holds 64:02).</summary>
        public int Owner { get; } = owner;

        public ManualResetEventSlim Written { get; } = new(false);

        /// <summary>Under queued: the queue it goes to once the outbound of <see cref="Finish"/> left.</summary>
        public IBattleResultGateway? Queue { get; init; }

        /// <summary>The outbound <see cref="Finish"/> wrote into (only the path that flushes it hands the result over).</summary>
        public Dictionary<long, List<byte[]>>? Outbound { get; init; }

        public bool Take() => Interlocked.Exchange(ref _taken, 1) == 0;
    }

    /// <summary>What <see cref="Finish"/> held back under queued: each connected seat with its Results, released together.</summary>
    private sealed class HeldOutcome(byte code)
    {
        private int _released;

        public byte Code { get; } = code;

        public long FinishedAt { get; } = Stopwatch.GetTimestamp();

        public List<(Seat Seat, ArenaBattleResult Result)> Seats { get; } = [];

        public bool TryRelease() => Interlocked.Exchange(ref _released, 1) == 0;

        /// <summary>True once the release began.</summary>
        public bool Released => Volatile.Read(ref _released) != 0;
    }

    /// <summary>
    /// In <see cref="Finish"/>, under the match lock: under merged with a storage of battle results, publishes the receipt and its wear as
    /// one result for the write (true); otherwise nothing (false).
    /// </summary>
    private bool PrepareBattleResult(ArenaMatchReceipt receipt, Dictionary<long, List<byte[]>> outbound)
    {
        if ((PersistenceRule & PersistenceTestingRule.Merged) == PersistenceTestingRule.None || _results is not { } storage)
            return false;
        var result = new BattleResult(receipt.MatchId, BattleResultKind.Arena, receipt.FinishedAt, receipt, WearEntriesOf(receipt));
        var queue = (PersistenceRule & PersistenceTestingRule.Queued) != PersistenceTestingRule.None ? _resultQueue : null;
        if (queue is not null)
            Volatile.Write(ref _held, new HeldOutcome(receipt.Code));
        Volatile.Write(ref _prepared, new PreparedResult(result, storage, Environment.CurrentManagedThreadId)
        {
            Queue = queue,
            Outbound = outbound,
        });
        ResultPublished?.Invoke();
        return true;
    }

    private bool HoldOutcome(Seat seat, ArenaBattleResult result)
    {
        if (_held is not { } held)
            return false;
        held.Seats.Add((seat, result));
        return true;
    }

    /// <summary>Hook: runs at the end of <see cref="Finish"/>, under the match lock, after every seat's outcome is held.</summary>
    internal Action? FinishEnded { get; set; }

    /// <summary>Under queued, after the Results loop of <see cref="Finish"/>: the settlement pair waits for the release too.</summary>
    private bool OutcomeHeld
    {
        get
        {
            FinishEnded?.Invoke();
            return _held is not null;
        }
    }

    private HandOverAtEnd HandOverWhenDone(Dictionary<long, List<byte[]>> outbound) => new(this, outbound);

    private readonly struct HandOverAtEnd : IDisposable
    {
        private readonly ArenaMatch _match;
        private readonly Dictionary<long, List<byte[]>> _outbound;

        public HandOverAtEnd(ArenaMatch match, Dictionary<long, List<byte[]>> outbound)
        {
            _match = match;
            _outbound = outbound;
        }

        public void Dispose() => _match.SubmitFinishedMatch(_outbound);
    }

    private void SubmitFinishedMatch(Dictionary<long, List<byte[]>> outbound)
    {
        if (_remote is not null) { SubmitRemote(outbound); return; }
        if (Volatile.Read(ref _prepared) is not { Queue: { } queue } prepared || !ReferenceEquals(prepared.Outbound, outbound) ||
            !prepared.Take())
            return;
        try
        {
            queue.Submit(prepared.Result, WearRoll, ReleaseOutcome);
        }
        catch (Exception exception)
        {
            Reject(prepared.Result);
            ConsoleLog.Error($"Arena match {Id}: records were not saved ({exception.GetType().Name}): {FirstLine(exception)}");
            ReleaseOutcome(null);
        }
        ResultSubmitted?.Invoke();
    }

    /// <summary>
    /// The release of a held outcome, once: <paramref name="outcome"/> is the storage's answer, or null when the storage does not hold the
    /// result (refused; its line came before).
    /// </summary>
    private void ReleaseOutcome(BattleResultOutcome? outcome)
    {
        if (Volatile.Read(ref _held) is not { } held || !held.TryRelease())
            return;
        var packet = ArenaBattleCodec.BuildOutcome(held.Code);
        var warnings = new List<string>();
        var released = new List<long>();
        lock (_gate)
        {
            foreach (var (seat, result) in held.Seats)
            {
                if (!ReferenceEquals(_seats[seat.Participant], seat) || !seat.Connected)
                    continue;
                ArenaBattleResults.Arm(result);
                if (_returns?.TryArmResults(seat.Admission, seat.Token, seat.Address, TimeSpan.FromMinutes(1)) == true)
                    Game.ArenaResultsPresence.Expect(result);
                else
                    warnings.Add($"Arena match {Id}: the Results return of p{seat.Participant} could not be armed.");
                SendAfterFinish(seat.Session.ConnectionId, [packet]);
                released.Add(seat.Session.ConnectionId);
            }
        }
        var after = Stopwatch.GetElapsedTime(held.FinishedAt);
        // Under journal the storage may not hold the result yet: the journal does, after its fsync.
        var journaled = ReferenceEquals(outcome, BattleResults.Journaled);
        if (outcome is not null && !journaled)
        {
            ConsoleLog.Info($"Arena match {Id}: records {(outcome.Applied ? "saved" : "already saved")}.");
            foreach (var item in outcome.Wear)
                ConsoleLog.Info($"Arena match {Id}: weapon wear, character {item.Entry.CharacterId} copy {item.Entry.WeaponInstanceId} " +
                    $"(level {item.Entry.Level}, {item.Entry.Players} players): {item.Note}.");
        }
        foreach (var warning in warnings)
            ConsoleLog.Warning(warning);
        ConsoleLog.Info($"Arena match {Id}: 64:02 released to {released.Count} seat(s) {after.TotalMilliseconds:0} ms after the end " +
            $"({(outcome is null ? "the result is not in the storage, see the line before" : journaled
                ? "the result is in the journal after its fsync; the storage applies it once it answers"
                : "the result is committed")}).");
        if (released.Count == 0)
            return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            foreach (var connection in released)
                SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                    TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
        });
    }

    private bool RecordAsBattleResult()
    {
        if (Volatile.Read(ref _prepared) is not { } prepared)
            return false;
        // Under queued the result is handed to the queue after the flush (SubmitFinishedMatch), never written here.
        if (prepared.Queue is not null)
            return true;
        if (!prepared.Take())
        {
            if (prepared.Owner == Environment.CurrentManagedThreadId && !prepared.Written.Wait(ResultWaitLimit))
                ConsoleLog.Warning($"Arena match {Id}: 64:02 leaves while the battle result is still being written.");
            return true;
        }
        try
        {
            BeforeRecording?.Invoke();
            Write(prepared.Result, prepared.Storage);
        }
        finally
        {
            prepared.Written.Set();
        }
        return true;
    }

    private void Write(BattleResult result, IBattleResultRepository storage)
    {
        BattleResultOutcome outcome;
        try
        {
            outcome = ApplyPatiently(storage, result, WearRoll, (attempt, error) =>
                ConsoleLog.Warning($"Arena match {Id}: records were not saved on attempt {attempt} of {ResultAttempts} " +
                    $"({FirstLine(error)}); trying again."));
        }
        catch (Exception exception)
        {
            Reject(result);
            if (StorageBreaker.IsTransient(exception))
                ConsoleLog.Warning($"Arena match {Id}: records were not saved: {FirstLine(exception)}");
            else
                ConsoleLog.Error($"Arena match {Id}: records were not saved ({exception.GetType().Name}): {FirstLine(exception)}");
            return;
        }
        ConsoleLog.Info($"Arena match {Id}: records {(outcome.Applied ? "saved" : "already saved")}.");
        foreach (var item in outcome.Wear)
            ConsoleLog.Info($"Arena match {Id}: weapon wear, character {item.Entry.CharacterId} copy {item.Entry.WeaponInstanceId} " +
                $"(level {item.Entry.Level}, {item.Entry.Players} players): {item.Note}.");
    }

    internal static BattleResultOutcome ApplyPatiently(IBattleResultRepository storage, BattleResult result, Func<int, int> roll,
        Action<int, Exception>? retrying = null)
    {
        var started = Stopwatch.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return storage.ApplyBattleResult(result, roll);
            }
            catch (Exception error) when (attempt < ResultAttempts && StorageBreaker.IsTransient(error) &&
                                          Stopwatch.GetElapsedTime(started) + ResultPauses[attempt - 1] < ResultRetryWindow)
            {
                retrying?.Invoke(attempt, error);
                Thread.Sleep(ResultPauses[attempt - 1]);
            }
        }
    }

    /// <summary>The whole result as one line on stderr, written and flushed before this returns.</summary>
    private static void Reject(BattleResult result)
    {
        var output = RejectedOutput ?? Console.Error;
        try
        {
            output.WriteLine(RejectedPrefix + JsonSerializer.Serialize(result));
            output.Flush();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
    }

    private static string FirstLine(Exception exception) => exception.Message.Split('\n')[0].Trim();
}
