namespace Legacy.Server.Battle;

/// <summary>The Honor of an Arena (battle mode 16) under testing.battleRewards retail.</summary>
public static class ArenaReward
{
    /// <summary>The Novice tier (080E tier 2).</summary>
    public const int NoviceTier = 2;

    /// <summary>The Veteran tier (080E tier 0).</summary>
    public const int VeteranTier = 0;

    /// <summary>The Honor of a win in the Novice and Veteran tiers.</summary>
    public const int LowTierWin = 2;

    /// <summary>The Honor of a win in the Elite and Musou tiers and in every tier above 3.</summary>
    public const int HighTierWin = 3;

    /// <summary>The Honor of a loss or a draw.</summary>
    public const int LossOrDraw = 1;

    /// <summary>The Honor of one participant of an Arena in tier <paramref name="tier"/>, 1..3 for every tier.</summary>
    public static int Of(int tier, bool victory) =>
        !victory ? LossOrDraw : tier is NoviceTier or VeteranTier ? LowTierWin : HighTierWin;

    /// <summary>The start line's label of the Arena's numbers.</summary>
    public const string HonorLabel =
        "an Arena's Honor is a win 2 in the Novice and Veteran tiers and 3 in the Elite and Musou tiers (and every tier above), " +
        "a loss or a draw 1, for every player on the side alike";
}
