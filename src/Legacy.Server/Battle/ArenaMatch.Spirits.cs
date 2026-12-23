using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// <see cref="SpiritsTestingRule"/>: the rule of the process, the copy each battle keeps from its start, and the start line.
/// </summary>
public sealed partial class ArenaMatch
{
    private static SpiritsTestingRule _spiritsRule = SpiritsTestingRule.None;

    /// <summary>The rule of every match started afterwards and of the town's pages (set once at start).</summary>
    public static void UseSpiritsRule(SpiritsTestingRule rule) => _spiritsRule = rule;

    public static SpiritsTestingRule SpiritsRule => _spiritsRule;

    private readonly SpiritsTestingRule _spirits = _spiritsRule;

    /// <summary>The start line: the parts and what each changes.</summary>
    public static string SpiritsStartLine(SpiritsTestingRule spirits)
    {
        if (spirits == SpiritsTestingRule.None)
            return "Spirits: None (no Spirit row under item loans, no general in a Campaign battle, the weapon's action set for every hit).";
        var parts = new List<string>();
        if (spirits.HasFlag(SpiritsTestingRule.Shelf))
            parts.Add("the Spirits a player holds fill the free rows of the special page under item loans");
        if (spirits.HasFlag(SpiritsTestingRule.Campaign))
            parts.Add("the enemy general stands in a Campaign battle and his Spirit goes to every winner once he fell");
        if (spirits.HasFlag(SpiritsTestingRule.Moves))
            parts.Add("a transformed player's hits use the general's action set");
        return $"Spirits: {spirits} ({string.Join("; ", parts)}).";
    }
}
