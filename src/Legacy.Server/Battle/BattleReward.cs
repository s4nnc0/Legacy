using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// The Honor of a finished Arena, Melee Confront or Mock Battle under testing.battleRewards retail
/// (<see cref="BattleRewardsTestingRule"/>).
/// </summary>
public static class BattleReward
{
    /// <summary>The Honor of a Mock Battle.</summary>
    public const int MockHonor = 0;

    /// <summary>The largest Honor the Results row carries (u8).</summary>
    public const int MaximumHonor = byte.MaxValue;

    private static BattleRewardsTestingRule _rule = BattleRewardsTestingRule.Off;

    /// <summary>The rule (set once at start, in the town and in the Battle process).</summary>
    public static void Use(BattleRewardsTestingRule rule) =>
        _rule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.battleRewards must be off or retail.");

    public static BattleRewardsTestingRule Rule => _rule;

    /// <summary>Whether the progress record takes the Honor of a receipt.</summary>
    public static bool Retail => _rule == BattleRewardsTestingRule.Retail;

    public static int Honor(byte mode, int tier, bool victory) =>
        mode == PvpKind.Mock.BattleMode ? MockHonor :
        mode == PvpKind.Arena.BattleMode ? Wire(ArenaReward.Of(tier, victory)) :
        Wire(victory ? (tier == 2 ? 2 : 3) : 1);

    /// <summary><paramref name="honor"/> within the u8 of the Results row, 0..255, so the receipt holds the number the row shows.</summary>
    public static int Wire(int honor) => Math.Clamp(honor, 0, MaximumHonor);

    /// <summary>The start line, or null under off (no line).</summary>
    public static string? StartLine(BattleRewardsTestingRule rule) => rule == BattleRewardsTestingRule.Off ? null :
        "Battle rewards: retail (a Mock Battle gives no Honor; " + MeleeHonorLabel + "; " + ArenaReward.HonorLabel + "; " + OtherHonorLabel +
        "; every battle's Honor goes into the progress " +
        "record with its receipt, once per match; gold, Ore, Fame and Status unchanged).";

    /// <summary>The label of the Honor of a battle other than a Mock Battle, a Melee and an Arena.</summary>
    public const string OtherHonorLabel =
        "the Honor of any other battle is a win 3, a Novice win 2, a loss or a draw 1";

    /// <summary>
    /// The label of a Melee-family battle's Honor (<see cref="MeleeReward"/>): the table of 40 cells by the players with a receipt row on
    /// each team and the place in the team.
    /// </summary>
    public const string MeleeHonorLabel =
        "a Melee's Honor is the table of 40 cells by the players with a receipt row on each team and the place in the team (3..14), " +
        "the same in every tier and for every objective";
}
