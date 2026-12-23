using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The element of a melee base and what it does to recovery.</summary>
public static partial class BattleBaseElements
{
    public const byte None = 0;
    public const byte Wind = 4;

    /// <summary>The value 0200.bin gives an ordinary base: no flame on the client.</summary>
    public const byte Unset = 6;

    public const byte EliteTier = 1;
    public const byte NoviceTier = 2;
    public const byte MusouTier = 3;

    /// <summary>The bases of a melee battle with element 0 (a white flame) for every ordinary base whose data leaves it unset.</summary>
    public static IReadOnlyList<CampaignMeleeBase> ForBattle(IReadOnlyList<CampaignMeleeBase> bases)
    {
        ArgumentNullException.ThrowIfNull(bases);
        return DrawTypes(bases.Select(item => item.Affinity == Unset && item.Type is >= 1 and <= 6 && !item.IsSupply && !item.IsFake
            ? item with { Affinity = None }
            : SupplyLaunchElement(item)).ToArray());
    }

    public const byte Fire = 1, Ice = 2, Vorpal = 3, Lightning = 5;

    /// <summary>The element level a base gives an attack.</summary>
    public const int HitLevel = 1;

    /// <summary>The Attack and Defense percentages of a base of one's own side with all four urns standing (the server's).</summary>
    public static (int Attack, int Defense) StatPercents(int element, bool standingSupply, byte tier)
    {
        if (tier == NoviceTier)
            return (0, 0);
        var step = tier == EliteTier ? 2 : 1;
        if (standingSupply)
        {
            var supply = tier is EliteTier or MusouTier ? 20 : 10;
            return (supply, supply);
        }
        return element switch
        {
            Fire => (10 * step, 10 * step),
            Ice => (0, 20 * step),
            Vorpal => (20 * step, 0),
            Wind => (0, 0),
            Lightning => (10 * step, 0),
            _ => (0, 10 * step),
        };
    }

    /// <summary>The recovery multiplier of a base of this element in a room of this tier.</summary>
    public static int RecoveryFactor(int element, bool standingSupply, byte tier)
    {
        if (tier == NoviceTier)
            return 1;
        var wind = element == Wind ? (tier == EliteTier ? 3 : 2) : 1;
        return Math.Max(wind, standingSupply ? 2 : 1);
    }
}
