using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static partial class ArenaResultsProtocol
{
    private static ResultsRankTestingRule _resultsRank = ResultsRankTestingRule.Off;

    /// <summary>The rule (set once at start, in the town and in the Battle process).</summary>
    public static void UseResultsRank(ResultsRankTestingRule rule) =>
        _resultsRank = Enum.IsDefined(rule)
            ? rule
            : throw new InvalidDataException($"testing.resultsRank must be off or retail; the configuration gives {rule:D}.");

    public static ResultsRankTestingRule ResultsRank => _resultsRank;

    /// <summary>Whether the 13:02 rows of <paramref name="mode"/> take the rank byte from testing.resultsRank.</summary>
    public static bool WritesResultsRank(byte mode) =>
        _resultsRank == ResultsRankTestingRule.Retail && !BattleReward.Retail && RanksRows(mode);

    /// <summary>The start line, or null under off (no line).</summary>
    public static string? ResultsRankStartLine(ResultsRankTestingRule rule) => rule == ResultsRankTestingRule.Off ? null :
        "Results rank: retail (13:02 row +56 of a Melee-family battle and an Arena is the place in the team - 1, 0..3: " +
        "Commanders Defeated, then K.O.s, then fewer Withdrawals, equal keys share a place; a Mock Battle keeps 0; " +
        "Honor, gold, Legacy Points and progress unchanged).";
}
