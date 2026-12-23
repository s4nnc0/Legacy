using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static CounterElementTestingRule _counterElementRule = CounterElementTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseCounterElementRule(CounterElementTestingRule rule) => _counterElementRule = rule;

    public static CounterElementTestingRule CounterElementRule => _counterElementRule;

    private readonly CounterElementTestingRule _counterElement = _counterElementRule;

    /// <summary>True for a counter report (flag 0x40) while this match's rule keeps counters without an element.</summary>
    private bool CounterWithoutElement(byte flags) =>
        (flags & GuardCounterHitFlag) != 0 && _counterElement == CounterElementTestingRule.Off;
}
