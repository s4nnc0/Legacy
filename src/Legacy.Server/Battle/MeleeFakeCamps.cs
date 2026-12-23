using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The fake camps of a melee world (bases of type 0, <see cref="CampaignMeleeBase.IsFake"/>) carry owner 0.</summary>
public static class MeleeFakeCamps
{
    /// <summary>The first base record of the world (owner byte of base 0).</summary>
    public const int WorldBasesOffset = 0x155;

    /// <summary>Writes owner 0 for every fake camp of <paramref name="bases"/> into a world built with them.</summary>
    public static void Unowned(Span<byte> world, IReadOnlyList<CampaignMeleeBase> bases)
    {
        ArgumentNullException.ThrowIfNull(bases);
        for (var index = 0; index < bases.Count && index < CampaignMeleeLayouts.MaximumBases; index++)
            if (bases[index].IsFake && WorldBasesOffset + index * 4 < world.Length)
                world[WorldBasesOffset + index * 4] = 0;
    }
}
