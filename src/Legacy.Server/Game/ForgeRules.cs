namespace Legacy.Server.Game;

/// <summary>The client's own Add Element arithmetic, so the server takes and rolls exactly what the confirm shows.</summary>
public static class ForgeRules
{
    /// <summary>Ore, item 174 of LoadData/4003/0000.bin table 6.</summary>
    public const ushort Ore = 174;

    public static IReadOnlyList<ushort> Orbs { get; } = [7, 9, 11, 13, 15];

    /// <summary>House furniture templates of the forges.</summary>
    public const ushort ForgeTemplate = 59, HeavyForgeTemplate = 77, LargeForgeTemplate = 78, MastersForgeTemplate = 225;

    public const byte MaximumElementLevel = 5;

    /// <summary>The element of a Level 2 orb: 1 Fire, 2 Ice, 3 Vorpal, 4 Wind, 5 Lightning; 0 for any other id.</summary>
    public static byte ElementOfOrb(ushort orb) => orb switch
    {
        7 => 1,
        9 => 2,
        11 => 3,
        13 => 4,
        15 => 5,
        _ => 0,
    };

    public static bool TryAddElement(byte type, byte level, ushort orb, out byte newType, out byte newLevel)
    {
        newType = ElementOfOrb(orb);
        newLevel = 0;
        if (newType == 0)
            return false;
        if (type == newType)
        {
            if (level >= MaximumElementLevel)
                return false;
            newLevel = checked((byte)(level + 1));
            return true;
        }
        newLevel = 1;
        return true;
    }

    /// <summary>Ore an attempt takes: 2 × weapon level.</summary>
    public static int OreFor(byte rank) => 2 * Math.Max(1, rank + 1);

    public static int RatePercent(byte rank, byte newLevel, byte technology, byte skill, byte tier, bool communal)
    {
        var weaponLevel = rank + 1;
        var rate = 65 + (technology >> 1) + skill - 12 * (weaponLevel + newLevel);
        rate = Math.Clamp(rate, 3, 90);
        if (weaponLevel > tier)
            rate = Math.Min(rate / 5, 5);
        if (communal)
            rate /= 3;
        return rate;
    }

    /// <summary>The rate the confirm shows: with an offset min(90, rate + offset), else the rate.</summary>
    public static int ShownPercent(int rate, int offset) => offset == 0 ? rate : Math.Min(90, rate + offset);

    /// <summary>The forge tier g of a furniture template (the highest weapon level at the full rate); 0 for anything else.</summary>
    public static byte TierOf(int template) => template switch
    {
        ForgeTemplate => 2,
        HeavyForgeTemplate => 4,
        LargeForgeTemplate or MastersForgeTemplate => 6,
        _ => 0,
    };

    public static string ElementName(byte type) => type switch
    {
        1 => "Fire",
        2 => "Ice",
        3 => "Vorpal",
        4 => "Wind",
        5 => "Lightning",
        _ => "none",
    };
}
