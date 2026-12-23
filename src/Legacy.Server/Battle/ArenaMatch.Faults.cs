using System.Diagnostics;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="FaultContainmentTestingRule.Contain"/> for a battle.</summary>
public sealed partial class ArenaMatch
{
    private static FaultContainmentTestingRule _faultRule = FaultContainmentTestingRule.Off;

    /// <summary>The rule of every match created afterwards and of every seat's leave (set once at start).</summary>
    public static void UseFaultContainment(FaultContainmentTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.faultContainment has an unknown value ({(int)rule}).");
        _faultRule = rule;
    }

    public static FaultContainmentTestingRule FaultRule => _faultRule;

    /// <summary>The error lines of battle faults, across every match.</summary>
    internal static readonly FaultLineBudget FaultLines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The fault lines one match keeps until its lock is released.</summary>
    private const int FaultLinesKept = 16;

    private readonly bool _containFaults = _faultRule == FaultContainmentTestingRule.Contain;
    private readonly bool[] _outcomeTold = new bool[ArenaBattleCodec.RoleCount];
    private bool _settlementPlanned;
    private List<string>? _faultLines;
    private int _faultLinesDropped;

    /// <summary>Set under the match lock when a fault ends the battle (<see cref="FinishFaulted"/>).</summary>
    private bool _faultEnd;

    /// <summary>The Results of the seats that were still loading when a fault ended the battle.</summary>
    private ArenaBattleResult?[]? _outcomeDeferred;

    /// <summary>What a fault boundary catches: everything but memory and stack exhaustion.</summary>
    internal static bool Containable(Exception exception) =>
        exception is not (OutOfMemoryException or InsufficientExecutionStackException);

    /// <summary>One line for an exception: its type, the first line of its message and the innermost methods it left.</summary>
    internal static string Describe(Exception exception)
    {
        var message = exception.Message.Split('\n')[0].Trim();
        string frames;
        try
        {
            frames = string.Join(" < ", new StackTrace(exception, false).GetFrames().Take(4)
                .Select(frame => frame.GetMethod() is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "?"));
        }
        catch (Exception reading) when (reading is not OutOfMemoryException)
        {
            frames = "?";
        }
        return $"{exception.GetType().Name}: {message} @ {(frames.Length == 0 ? "?" : frames)}";
    }

    /// <summary>The outcome of a battle ended by a fault: judged as at the time limit; a draw before the battle started.</summary>
    private ArenaOutcomeCode FaultOutcome()
    {
        if (_startedAt is null)
            return ArenaOutcomeCode.Draw;
        try
        {
            return TimeLimitOutcome();
        }
        catch (Exception exception) when (Containable(exception))
        {
            NoteFault($"Arena match {Id}: the judgment of the faulted battle failed too ({Describe(exception)}); it ends as a draw (faultContainment).");
            return ArenaOutcomeCode.Draw;
        }
    }

    /// <summary>Under the match lock, after a fault of <paramref name="where"/>: the battle ends now unless it is over.</summary>
    private void FinishFaulted(string where, Exception exception, Dictionary<long, List<byte[]>> outbound)
    {
        var open = Outcome is null;
        if (open)
        {
            _faultEnd = true;
            Finish(FaultOutcome(), outbound, $"fault in {where}");
        }
        NoteFault($"Arena match {Id}: fault in {where} ({Describe(exception)}); " + (open
            ? $"the battle is finished with code {(byte?)Outcome}: 64:02 and the Results to every connected seat"
            : $"the battle was already over (code {(byte?)Outcome}), its end stands") + " (faultContainment).");
    }

    /// <summary>Under the match lock, when the end faulted after its outcome was set.</summary>
    private void FinishMinimal(ArenaOutcomeCode code, Dictionary<long, List<byte[]>> outbound, Exception exception)
    {
        if (_remote is not null) _held ??= new HeldOutcome((byte)code);
        var elapsed = _startedAt is { } started ? _clock() - started : TimeSpan.Zero;
        ArenaResultRow[] rows = [];
        var rowsFailed = false;
        try
        {
            rows = Participants.Select(item => new ArenaResultRow(item.Team, item.AccountId, item.CharacterId, item.Name,
                _commanders[item.Index], _withdrawals[item.Index], _arenaExitWithoutReceipt ? 0 : BattleRewardsOn ? RewardHonor(code, item) : SupportTableOn ? SupportTableHonor(code, item) : HonorOf(code, item.Team))
            {
                TotalKnockouts = _knockouts[item.Index],
            }).ToArray();
        }
        catch (Exception again) when (Containable(again))
        {
            // The Results then show no rows; 64:02 still goes, and the line below says so.
            rows = [];
            rowsFailed = true;
        }
        var settle = new List<long>();
        if (!_settlementPlanned && _held is null)
            foreach (var participant in Participants)
                if (_outcomeTold[participant.Index] && !IsDeferred(participant.Index) &&
                    _seats[participant.Index] is { Connected: true } told)
                    settle.Add(told.Session.ConnectionId);
        int sent = 0, failed = 0, deferred = 0;
        foreach (var participant in Participants)
        {
            if (_outcomeTold[participant.Index] || _seats[participant.Index] is not { Connected: true } seat)
                continue;
            try
            {
                var result = new ArenaBattleResult(Id, participant.AccountId, participant.CharacterId, participant.Team, code,
                    _commanders[participant.Index], _withdrawals[participant.Index], _arenaExitWithoutReceipt ? 0 : BattleRewardsOn ? RewardHonor(code, participant) : SupportTableOn ? SupportTableHonor(code, participant) : HonorOf(code, participant.Team), elapsed,
                    participant.SourceScene, participant.SourceSpawn, rows)
                {
                    Mode = Rules.Mode,
                    Battlefield = Rules.Battlefield,
                };
                if (!seat.Populated)
                {
                    Defer(participant.Index, result);
                    deferred++;
                    continue;
                }
                if (_remote is not null) { HoldRemote(seat, result); _outcomeTold[participant.Index] = true; continue; }
                ArenaBattleResults.Arm(result);
                if (_returns?.TryArmResults(seat.Admission, seat.Token, seat.Address, TimeSpan.FromMinutes(1)) == true)
                    Game.ArenaResultsPresence.Expect(result);
                Queue(outbound, participant.Index, [ArenaBattleCodec.BuildOutcome((byte)code)]);
                _outcomeTold[participant.Index] = true;
                settle.Add(seat.Session.ConnectionId);
                sent++;
            }
            catch (Exception again) when (Containable(again))
            {
                failed++;
            }
        }
        if (settle.Count > 0)
        {
            _settlementPlanned = true;
            var connections = settle.ToArray();
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                foreach (var connection in connections)
                    SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                        TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
            });
        }
        var records = _receiptToRecord is not null || _prepared is not null ? "its records are written after the lock" : "no records are written";
        NoteFault($"Arena match {Id}: fault in the end ({Describe(exception)}); 64:02 code {(byte)code} and the Results by the " +
            $"short end to {sent} seat(s)" + (deferred > 0 ? $", {deferred} loading seat(s) at their first report" : "") +
            (failed > 0 ? $", {failed} seat(s) failed again" : "") +
            (rowsFailed ? ", the Results rows could not be built (none shown)" : "") + $"; {records} (faultContainment).");
        if (_remote is not null) NoteFault($"Arena match {Id}: the short end of the Battle process sends no 64:02 itself: the {_held?.Seats.Count ?? 0} held seat(s) get it once the town armed their Results.");
    }

    private bool IsDeferred(int participant) => _outcomeDeferred?[participant] is not null;

    /// <summary>Under the match lock: a loading seat's Results wait for its first report after its population.</summary>
    private void Defer(int participant, ArenaBattleResult result)
    {
        (_outcomeDeferred ??= new ArenaBattleResult?[ArenaBattleCodec.RoleCount])[participant] = result;
        _outcomeTold[participant] = true;
    }

    /// <summary>Under the match lock, at a seat's first report after its population (its held pushes went first).</summary>
    private void TellDeferred(int participant, Seat seat)
    {
        if (_outcomeDeferred?[participant] is not { } result || Outcome is not { } code)
            return;
        _outcomeDeferred[participant] = null;
        if (_held is { Released: false } held)
        {
            held.Seats.Add((seat, result));
            ConsoleLog.Info($"Arena match {Id}: p{participant} was loading at the end of the faulted battle; its 64:02 follows the release.");
            return;
        }
        if (_remote is not null) { TellDeferredRemote(participant, seat, code); return; }
        ArenaBattleResults.Arm(result);
        var armed = _returns?.TryArmResults(seat.Admission, seat.Token, seat.Address, TimeSpan.FromMinutes(1)) == true;
        if (armed)
            Game.ArenaResultsPresence.Expect(result);
        var connection = seat.Session.ConnectionId;
        ArenaBattleChannel.TrySend(connection, [ArenaBattleCodec.BuildOutcome((byte)code)]);
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            SendAfterFinish(connection, [TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
                TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary)]);
        });
        ConsoleLog.Info($"Arena match {Id}: p{participant} was loading at the end of the faulted battle; 64:02 code {(byte)code} " +
            $"now, at its first report in the battle" + (armed ? "." : "; its Results return could not be armed."));
    }

    /// <summary>Under the match lock: one fault line for after the lock (bounded per match).</summary>
    private void NoteFault(string line)
    {
        var lines = _faultLines ??= new List<string>(2);
        if (lines.Count < FaultLinesKept)
            lines.Add(line);
        else
            _faultLinesDropped++;
    }

    /// <summary>Under the match lock: the fault lines kept so far, or null.</summary>
    private string[]? TakeFaultLines()
    {
        if (_faultLines is not { Count: > 0 } lines)
            return null;
        if (_faultLinesDropped > 0)
        {
            lines.Add($"Arena match {Id}: {_faultLinesDropped} more fault line(s) left out.");
            _faultLinesDropped = 0;
        }
        var taken = lines.ToArray();
        lines.Clear();
        return taken;
    }

    /// <summary>
    /// After the match lock: each line as one error line, within the budget; a log write that throws does not leave
    /// (<see cref="LastChance.GuardedLine"/>), so the records and the flush that follow still run.
    /// </summary>
    private static void WriteFaultLines(string[]? lines)
    {
        if (lines is null)
            return;
        foreach (var line in lines)
            if (FaultLines.Admit(line) is { } admitted)
                LastChance.GuardedLine(true, admitted);
    }

    /// <summary>After the match lock of a contained path: the records, then, whatever they did, the flush and the hand-over.</summary>
    private void EndContained(Dictionary<long, List<byte[]>> outbound, bool ledger)
    {
        try
        {
            RecordFinishedMatch();
        }
        finally
        {
            if (!ledger || !LedgerFlush(outbound)) Flush(outbound);
            SubmitFinishedMatch(outbound);
        }
    }

    private IReadOnlyList<byte[]> ReportContained(int participant, uint sequence, ushort tick, ReadOnlySpan<byte> payload,
        IReadOnlyList<ClientWorldObservation> observations, List<ArenaBattleCodec.ClientEvent> events, List<byte[]> responses,
        Dictionary<long, List<byte[]>> outbound, DateTimeOffset arrival, long ledgerStart, HeldConsoleLines.Scope held)
    {
        bool go;
        string[]? faults;
        lock (_gate)
        {
            try
            {
                go = ReportLocked(participant, sequence, tick, payload, observations, events, responses, outbound, arrival, ledgerStart);
                if (go) FlushInGate(outbound, ledger: true);
            }
            catch (Exception exception) when (Containable(exception))
            {
                FinishFaulted("a report", exception, outbound);
                go = true;
            }
            faults = TakeFaultLines();
        }
        held.Dispose();
        WriteFaultLines(faults);
        AfterGate("report", outbound);
        if (go)
            EndContained(outbound, ledger: true);
        return responses;
    }

    private void LeaveContained(long connectionId, Dictionary<long, List<byte[]>> outbound, HeldConsoleLines.Scope held)
    {
        bool go;
        string[]? faults;
        lock (_gate)
        {
            try
            {
                go = LeaveLocked(connectionId, outbound);
                if (go) FlushInGate(outbound, ledger: false);
            }
            catch (Exception exception) when (Containable(exception))
            {
                FinishFaulted("a seat's leave", exception, outbound);
                go = true;
            }
            faults = TakeFaultLines();
        }
        held.Dispose();
        WriteFaultLines(faults);
        AfterGate("leave", outbound);
        if (go)
            EndContained(outbound, ledger: false);
    }

    private void TickContained(Dictionary<long, List<byte[]>> outbound, HeldConsoleLines.Scope held)
    {
        var stop = false;
        string[] lines;
        string[]? faults;
        lock (_gate)
        {
            try
            {
                lines = TickLocked(outbound, ref stop);
                FlushInGate(outbound, ledger: false);
            }
            catch (Exception exception) when (Containable(exception))
            {
                FinishFaulted("the clock", exception, outbound);
                stop = true;
                lines = TakeAuthorityLines();
            }
            faults = TakeFaultLines();
        }
        held.Dispose();
        WriteFaultLines(faults);
        AfterGate("tick", outbound);
        EndContained(outbound, ledger: false);
        WriteAuthorityLines(lines);
        if (stop) Stop();
    }

    /// <summary>
    /// <see cref="MatchClockTestingRule.ResilientFinish"/>, after the last failed tick: the battle ends as after a fault inside it, outside
    /// every other path; false when that end threw too.
    /// </summary>
    private bool FinishAfterClockFaults(Exception last)
    {
        var outbound = new Dictionary<long, List<byte[]>>();
        try
        {
            using var handOver = HandOverWhenDone(outbound);
            using var held = HoldLines();
            string[]? faults;
            lock (_gate)
            {
                FinishFaulted($"{MaximumClockFaults} ticks in a row", last, outbound);
                faults = TakeFaultLines();
            }
            held.Dispose();
            WriteFaultLines(faults);
            EndContained(outbound, ledger: false);
            return true;
        }
        catch (Exception exception) when (Containable(exception))
        {
            if (FaultLines.Admit($"Arena match {Id}: the end after {MaximumClockFaults} failed ticks failed too " +
                    $"({Describe(exception)}); the clock stops.") is { } line)
                LastChance.GuardedLine(true, line);
            return false;
        }
    }
}
