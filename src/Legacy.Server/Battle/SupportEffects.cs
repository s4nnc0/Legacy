using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public static class SupportEffects
{
    public static SupportEffectsTestingRule Rule { get; private set; } = SupportEffectsTestingRule.Off;

    /// <summary>Whether Character Info shows the Honor of the records.</summary>
    public static bool Total => (Rule & SupportEffectsTestingRule.Total) != 0;

    public static void Use(SupportEffectsTestingRule rule) =>
        Rule = SupportEffectsTestingRules.Defined(rule) ? rule : throw new InvalidDataException(SupportEffectsTestingRules.Refusal(rule));

    /// <summary>The start line, or null under off (no line).</summary>
    public static string? StartLine(SupportEffectsTestingRule rule, ServerItemTestingRule items)
    {
        if (rule == SupportEffectsTestingRule.Off)
            return null;
        var honor = (rule & SupportEffectsTestingRule.Table) == 0
            ? "every battle's Honor unchanged"
            : "a Melee's Honor is the table by the players with a receipt row and the place in the team (3..14), an Arena's a win 2 in " +
              "the Novice and Veteran tiers and 3 above, a loss or a draw 1, a Mock Battle's 0, a row without a receipt 0; " +
              ((items & ServerItemTestingRule.Honor) != 0
                  ? "then the support item's factor (testing.serverItems honor), truncated: Buddhist Scriptures and the six items mixed " +
                    "with them × 1.5, Confucian Classics × 2; an Arena loss of 1 stays 1 under × 1.5, as the Battle Report computes it"
                  : "no support item's factor, the plain base: testing.serverItems has no honor");
        return $"Support effects: {rule} ({honor}" + ((rule & SupportEffectsTestingRule.Total) == 0
            ? "" : "; Character Info shows the Honor of the Arena and Melee records together, 03:12 record +4") + ").";
    }
}
