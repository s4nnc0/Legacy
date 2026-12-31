using System.Diagnostics;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="BattleTickTestingRule"/>: the steps of the battle clock between its full ticks.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>Failed quick steps in a row after which a battle goes on with its full ticks only.</summary>
    public const int MaximumQuickFaults = 40;

    /// <summary>The least time between two values of a running gauge (the Musou charge, the held guard) from quick steps.</summary>
    public static readonly TimeSpan GaugeStep = TimeSpan.FromMilliseconds(90);

    private static volatile BattleTickTestingRule _battleTickRule = BattleTickTestingRule.Four;

    /// <summary>The rule set at the start.</summary>
    public static BattleTickTestingRule BattleTickRule => _battleTickRule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void UseBattleTickRule(BattleTickTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleTick must be four, twenty or sixty; the configuration gives {rule:D}.");
        _battleTickRule = rule;
    }

    /// <summary>The steps of the clock in one full tick, the full tick itself included.</summary>
    internal static int StepsPerTick(BattleTickTestingRule rule) => rule switch
    {
        BattleTickTestingRule.Twenty => 5,
        BattleTickTestingRule.Sixty => 15,
        _ => 1,
    };

    /// <summary>The start line of testing.battleTick.</summary>
    public static string BattleTickStartLine()
    {
        var steps = StepsPerTick(_battleTickRule);
        return $"Battle tick: {_battleTickRule} (" + (steps == 1
            ? $"one tick every {TickInterval.TotalMilliseconds:0} ms)."
            : $"{steps * 1000 / (int)TickInterval.TotalMilliseconds} steps a second: the returns of fallen players, the held guard, the Musou charge, the ends of " +
              $"Life x2 and of the element states and the end of the battle; the troops, the bases and the map every {TickInterval.TotalMilliseconds:0} ms).");
    }

    private readonly int _stepsPerTick = StepsPerTick(_battleTickRule);
    private bool _quickStep;
    private int _quickFaults;
    private DateTimeOffset _chargedAt;

    /// <summary>The full ticks and the quick steps of this battle's clock so far.</summary>
    internal (long Full, long Quick) ClockSteps => (Interlocked.Read(ref _fullTicks), Interlocked.Read(ref _quickTicks));

    private long _fullTicks;
    private long _quickTicks;
    private long _latestStepMs;

    /// <summary>The clock under twenty and sixty, until <paramref name="stop"/>.</summary>
    private async Task RunStepClock(CancellationToken stop)
    {
        var grid = new StepGrid(_stepsPerTick, Stopwatch.GetElapsedTime(0));
        while (!stop.IsCancellationRequested)
        {
            for (var wait = grid.Wait(Stopwatch.GetElapsedTime(0)); wait > TimeSpan.Zero; wait = grid.Wait(Stopwatch.GetElapsedTime(0)))
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), stop);
            var now = Stopwatch.GetElapsedTime(0);
            var late = (long)-grid.Wait(now).TotalMilliseconds;
            if (late > Interlocked.Read(ref _latestStepMs)) Interlocked.Exchange(ref _latestStepMs, late);
            var full = grid.Full(now);
            if (full)
            {
                Interlocked.Increment(ref _fullTicks);
                _remote?.Ticked();
                ClockTick();
            }
            else
            {
                Interlocked.Increment(ref _quickTicks);
                QuickClockStep(QuickTick);
            }
            grid.Ended(full, Stopwatch.GetElapsedTime(0));
        }
    }

    /// <summary>One step between two full ticks; under Stop an exception leaves the clock loop as a full tick's does.</summary>
    internal void QuickClockStep(Action step)
    {
        if (_quickFaults >= MaximumQuickFaults)
            return;
        if (_clockRule == MatchClockTestingRule.Stop)
        {
            step();
            return;
        }
        try
        {
            step();
            _quickFaults = 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var faults = ++_quickFaults;
            if (faults <= 3 || faults == MaximumQuickFaults)
                ConsoleLog.Warning($"Arena match {Id}: quick step failed ({faults} in a row): {exception.GetType().Name}: {exception.Message}" +
                    (faults == MaximumQuickFaults ? "; the battle goes on with its full ticks." : ""));
        }
    }

    internal void QuickTick()
    {
        _quickStep = true;
        try
        {
            Tick();
        }
        finally
        {
            _quickStep = false;
        }
    }

    /// <summary>The quick step inside the match lock, its parts in the order of the full tick (<see cref="TickLocked"/>).</summary>
    private string[] QuickTickLocked(Dictionary<long, List<byte[]>> outbound)
    {
        if (Outcome is not null || _startedAt is not { } started)
            return TakeAuthorityLines();
        var now = _clock();
        if (now - _chargedAt >= GaugeStep) ChargeMusou(now, outbound);
        GuardTick(now, outbound);
        if (LifeTwiceTimer) LifeTwiceTick(now, outbound);
        if (BurnShown) BurnStatesTick(now, outbound); else
        if (ElementStatesOn) ElementStatesTick(now, outbound);
        ReturnFallen(now, outbound);
        if (SpawnedRoleEvents) DeliverOwedGauges(outbound);
        if (HasMeleeObjective) ObjectiveTick(outbound);
        if (EndSettleOn) SettleAtLimit(now, outbound); else
        if (now - started >= TimeSpan.FromSeconds(Rules.TimeLimitSeconds))
            Finish(TimeLimitOutcome(), outbound, "time limit");
        if (EndSettleOn) SettleDue(now, outbound);
        return TakeAuthorityLines();
    }

    /// <summary>One line at the end of a battle under twenty and sixty: how often its clock really came.</summary>
    private void LogClockSteps()
    {
        var (full, quick) = ClockSteps;
        var seconds = Math.Max(0.001, (_clock() - _registeredAt).TotalSeconds);
        AuthorityLine($"battle clock: {full} full ticks and {quick} quick steps in {seconds:0} s ({((full + quick) / seconds).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} " +
            $"a second), the latest {Interlocked.Read(ref _latestStepMs)} ms late.");
    }

    /// <summary>The times of the clock's steps, from <paramref name="start"/>.</summary>
    internal sealed class StepGrid(int stepsPerTick, TimeSpan start)
    {
        private readonly TimeSpan _step = TickInterval / stepsPerTick;
        private TimeSpan _tick = start + TickInterval;
        private TimeSpan _next = start + TickInterval / stepsPerTick;

        /// <summary>The time left to the next step; zero or less when it is due.</summary>
        public TimeSpan Wait(TimeSpan now) => _next - now;

        /// <summary>Whether the step that runs at <paramref name="now"/> is the full tick.</summary>
        public bool Full(TimeSpan now) => now >= _tick;

        /// <summary>
        /// The step has ended at <paramref name="now"/> (<paramref name="full"/>: it was the full tick): sets the time of the next one.
        /// </summary>
        public void Ended(bool full, TimeSpan now)
        {
            if (full)
                _tick = now + TickInterval;
            // The first place after now, counted back from the next full tick; the full tick itself when that is due.
            _next = _tick - _step * Math.Max(0, (_tick - now - TimeSpan.FromTicks(1)).Ticks / _step.Ticks);
        }
    }
}
