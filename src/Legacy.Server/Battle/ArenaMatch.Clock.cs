using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The battle clock's handling of a failed tick (<see cref="MatchClockTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>Failed ticks in a row (40 × 250 ms = 10 s) after which a resilient clock stops the battle.</summary>
    public const int MaximumClockFaults = 40;

    private static MatchClockTestingRule _matchClockRule = MatchClockTestingRule.Stop;

    public static void UseMatchClockRule(MatchClockTestingRule rule) => _matchClockRule = rule;

    public static MatchClockTestingRule MatchClockRule => _matchClockRule;

    private readonly MatchClockTestingRule _clockRule = _matchClockRule;
    private int _clockFaults;

    /// <summary>True once the clock was stopped (the end of the battle, or too many failed ticks).</summary>
    internal bool ClockStopped => _loop?.IsCancellationRequested == true;

    private void ClockTick() => RunClockTick(Tick);

    internal void RunClockTick(Action tick)
    {
        if (_clockRule == MatchClockTestingRule.Stop)
        {
            tick();
            return;
        }
        try
        {
            tick();
            _clockFaults = 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var faults = ++_clockFaults;
            if (faults <= 3 || faults % 20 == 0)
                ConsoleLog.Warning($"Arena match {Id}: tick failed ({faults} in a row): {exception.GetType().Name}: {exception.Message}");
            if (faults < MaximumClockFaults)
                return;
            if (_clockRule == MatchClockTestingRule.ResilientFinish)
            {
                ConsoleLog.Warning($"Arena match {Id}: {faults} failed ticks in a row; the battle is finished and its clock stopped.");
                FinishAfterClockFaults(exception);
                Stop();
                return;
            }
            ConsoleLog.Warning($"Arena match {Id}: {faults} failed ticks in a row; the battle is stopped and its seats released.");
            Stop();
        }
    }
}
