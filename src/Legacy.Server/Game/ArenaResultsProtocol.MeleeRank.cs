using Legacy.Server.Battle;

namespace Legacy.Server.Game;

/// <summary>
/// The rank suffix of a Melee-family battle's Results rows under testing.battleRewards retail: row byte +56 indexes the four text ids
/// 0x1200F2..0x1200F5.
/// </summary>
public static partial class ArenaResultsProtocol
{
    /// <summary>The rank suffix's offset in a 69-byte row.</summary>
    public const int RankOffset = 56;

    private static void WriteMeleeRank(byte[] blob, int at, ArenaBattleResult result, ArenaResultRow row)
    {
        if (!BattleReward.Retail || !RanksRows(result.Mode))
            return;
        blob[at + RankOffset] = MeleeRankOf(result, row);
    }

    /// <summary>
    /// Whether the Results of <paramref name="mode"/> carry the rank byte under testing.battleRewards retail: a Melee-family battle and an
    /// Arena.
    /// </summary>
    public static bool RanksRows(byte mode) => mode == PvpKind.Melee.BattleMode || mode == PvpKind.Arena.BattleMode;

    public static byte MeleeRankOf(ArenaBattleResult result, ArenaResultRow row)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(row);
        var team = result.Rows.Where(item => item.Team == row.Team).ToArray();
        var index = Array.FindIndex(team, item => ReferenceEquals(item, row));
        if (index < 0)
            return 0;
        var places = MeleeReward.Places(team.Select(item => new MeleeReward.Standing(item.Knockouts, item.TotalKnockouts, item.Withdrawals)).ToArray(),
            team.Select(HasMeleeReceipt).ToArray());
        return MeleeReward.Rank(places[index]);
    }

    /// <summary>Whether a Melee Results row has a receipt row.</summary>
    private static bool HasMeleeReceipt(ArenaResultRow row) => row.Honor >= MeleeReward.MinimumHonor;
}
