using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>The Blacksmith's arithmetic as the client computes it, so the server charges exactly what the client shows.</summary>
public static class BlacksmithRules
{
    /// <summary>Temper gold factor by the 0-based catalog rank.</summary>
    private static readonly int[] TemperFactor = [2, 5, 10, 20, 30, 60];

    /// <summary>
    /// The highest weapon level (1..6) a Status may temper: Status 0..3 → 1, 4 → 2, 5..6 → 3, 7..10 → 4, 11..12 → 5, 13..20 → 6, above 20 →
    /// none.
    /// </summary>
    public static int HighestTemperableLevel(byte status) => status switch
    {
        <= 3 => 1,
        4 => 2,
        <= 6 => 3,
        <= 10 => 4,
        <= 12 => 5,
        <= 20 => 6,
        _ => 0,
    };

    /// <summary>A weapon's level 1..6 from its catalog id; ids above 0x21E count as level 1.</summary>
    public static int WeaponLevel(ushort catalogId) => catalogId is 0 or > 0x21E ? 1 : (catalogId - 1) % 6 + 1;

    public static bool StatusAllowsTemper(ushort catalogId, byte status) => WeaponLevel(catalogId) <= HighestTemperableLevel(status);

    /// <summary>Gems for the next temper level from level 0..4.</summary>
    public static int GemsForNextLevel(int level) =>
        level is >= 0 and < WeaponInstance.MaximumTemperLevelPerStat ? level + 1 : throw new ArgumentOutOfRangeException(nameof(level));

    /// <summary>Cumulative temper points of a level.</summary>
    public static int PointsOf(int level) => level * (level + 1) / 2;

    /// <summary>The Temper price: floor(floor(T[rank]·(L+1)·3000 / (300+A+B)) / 10)·10.</summary>
    public static long TemperPrice(byte rank, int level, ushort a, uint b)
    {
        if (rank >= TemperFactor.Length)
            throw new ArgumentOutOfRangeException(nameof(rank));
        var divisor = 300UL + a + b;
        var raw = (ulong)TemperFactor[rank] * (ulong)(level + 1) * 3000UL / divisor;
        return (long)(raw / 10 * 10);
    }

    /// <summary>
    /// The temper level of a stat by its gem id: 1 Musou (Ruby), 2 Defense (Jade), 3 Life (Blue Orb), 4 Damage (Yellow Orb), 5 Attack
    /// (Amber).
    /// </summary>
    public static byte LevelOf(WeaponInstance weapon, ushort gem) => gem switch
    {
        1 => weapon.MusouTemperLevel,
        2 => weapon.DefenseTemperLevel,
        3 => weapon.LifeTemperLevel,
        4 => weapon.DamageTemperLevel,
        5 => weapon.AttackTemperLevel,
        _ => throw new ArgumentOutOfRangeException(nameof(gem)),
    };

    public static WeaponInstance WithTemperLevel(WeaponInstance weapon, ushort gem, byte level) => gem switch
    {
        1 => weapon with { MusouTemperLevel = level },
        2 => weapon with { DefenseTemperLevel = level },
        3 => weapon with { LifeTemperLevel = level },
        4 => weapon with { DamageTemperLevel = level },
        5 => weapon with { AttackTemperLevel = level },
        _ => throw new ArgumentOutOfRangeException(nameof(gem)),
    };

    public static byte SpecialOf(WeaponInstance weapon, ushort gem) => gem switch
    {
        1 => weapon.MusouSpecialUpgrade,
        2 => weapon.DefenseSpecialUpgrade,
        3 => weapon.LifeSpecialUpgrade,
        4 => weapon.DamageSpecialUpgrade,
        5 => weapon.AttackSpecialUpgrade,
        _ => throw new ArgumentOutOfRangeException(nameof(gem)),
    };

    public static WeaponInstance WithSpecial(WeaponInstance weapon, ushort gem, byte special) => gem switch
    {
        1 => weapon with { MusouSpecialUpgrade = special },
        2 => weapon with { DefenseSpecialUpgrade = special },
        3 => weapon with { LifeSpecialUpgrade = special },
        4 => weapon with { DamageSpecialUpgrade = special },
        5 => weapon with { AttackSpecialUpgrade = special },
        _ => throw new ArgumentOutOfRangeException(nameof(gem)),
    };
}
