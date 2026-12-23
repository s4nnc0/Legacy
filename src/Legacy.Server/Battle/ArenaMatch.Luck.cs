using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LuckTestingRule _luckRule = LuckTestingRule.Fixed;

    /// <summary>The rule of every match created afterwards (testing.luck, set once at start).</summary>
    public static void UseLuckRule(LuckTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.luck must be fixed or random.");
        _luckRule = rule;
    }

    public static LuckTestingRule LuckRule => _luckRule;

    private readonly LuckTestingRule _luck = _luckRule;

    private bool LuckRandom => _luck == LuckTestingRule.Random;

    public static string LuckStartLine(LuckTestingRule rule) => rule == LuckTestingRule.Random
        ? "Luck: Random (a Battle Spear / Flute advance draws every participant's luck: event 87 (participant, value) to " +
          "every seat before the holder's event 1, values 0..25 without 20 = types 15..40 without 35; each client's selectors " +
          "and class-21 timers mirrored; a late seat gets every drawn value; ordered in-lock flush; end band -0.25..+1 s, " +
          "+10 s after dropped steps)."
        : "Luck: Fixed (no event 87; the class-21 advance, and every advance it remaps while it runs, is type 15).";
}
