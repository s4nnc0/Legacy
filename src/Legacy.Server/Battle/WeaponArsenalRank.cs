using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public static class WeaponArsenalRank
{
    public static ArsenalRankTestingRule Rule { get; private set; } = ArsenalRankTestingRule.Mixed;

    public static void Use(ArsenalRankTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.arsenalRank must be mixed or six.");
        Rule = rule;
    }

    /// <summary>The rule's start line.</summary>
    public static string StartLine(ArsenalRankTestingRule rule) => $"Arsenal rank: {rule} (" + (rule == ArsenalRankTestingRule.Six
        ? "every line of the testing arsenal at its highest lent rank: rank 5, the client's level 6 (the line's \"True\" weapon; " +
          "the lists carry Status 13) under testing.weapons playable and playableWithCorruption, rank 4 under released"
        : "line k of the testing arsenal at rank k mod 6, or the nearest lent rank below it") + ").";
}
