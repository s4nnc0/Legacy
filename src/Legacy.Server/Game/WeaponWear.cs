using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class WeaponWear
{
    public const int Full = WeaponInstance.MaximumDurability;

    public const ushort CraftsmansSash = 30, BlacksmithsSash = 31;

    public const int BlacksmithRecovery = 10;

    /// <summary>The durability a battle takes from a tempered weapon.</summary>
    public static int LossPerBattle(int level, int temperPoints, int players) =>
        Math.Max(1, (Math.Max(1, level) - 1) + Math.Max(0, temperPoints) / 4 - Math.Max(0, players) / 2);

    /// <summary>The copy's durability as it stands (a stored 0 is a copy that never wore: full).</summary>
    public static int DurabilityOf(WeaponInstance weapon) => weapon.TemperDurability == 0 ? Full : weapon.TemperDurability;

    /// <summary>
    /// The copy after one battle: unchanged without temper or under the Craftsman's Sash; +10 under the Blacksmith's Sash.
    /// </summary>
    public static WeaponInstance AfterBattle(WeaponInstance weapon, int level, int players, Func<int, int> roll, out string note,
        ushort support = 0)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        ArgumentNullException.ThrowIfNull(roll);
        if (weapon.UsedTemperPoints <= 0)
        {
            note = "no temper, no wear";
            return weapon;
        }
        var before = DurabilityOf(weapon);
        if (Battle.BattleItemElements.Has(support, BlacksmithsSash))
        {
            var recovered = Math.Min(Full, before + BlacksmithRecovery);
            note = $"Blacksmith's Sash: durability {before} + {BlacksmithRecovery} = {recovered}";
            return recovered == before ? weapon : weapon with { TemperDurability = (byte)recovered };
        }
        if (Battle.BattleItemElements.Has(support, CraftsmansSash))
        {
            note = $"Craftsman's Sash: no wear (durability {before})";
            return weapon;
        }
        var loss = LossPerBattle(level, weapon.UsedTemperPoints, players);
        if (before > 1)
        {
            var after = Math.Max(1, before - loss);
            note = $"durability {before} - {loss} = {after}{(before - loss < 1 ? " (the wear stops at 1)" : "")}";
            return weapon with { TemperDurability = (byte)after };
        }
        byte[] levels = [weapon.AttackTemperLevel, weapon.DamageTemperLevel, weapon.DefenseTemperLevel, weapon.LifeTemperLevel,
            weapon.MusouTemperLevel];
        var tempered = Enumerable.Range(0, levels.Length).Where(stat => levels[stat] > 0).ToArray();
        var stat = tempered[roll(tempered.Length)];
        note = $"used at durability {before}: one {StatName(stat)} star lost ({levels[stat]} -> {levels[stat] - 1}), durability full";
        var worn = stat switch
        {
            0 => weapon with { AttackTemperLevel = (byte)(levels[0] - 1) },
            1 => weapon with { DamageTemperLevel = (byte)(levels[1] - 1) },
            2 => weapon with { DefenseTemperLevel = (byte)(levels[2] - 1) },
            3 => weapon with { LifeTemperLevel = (byte)(levels[3] - 1) },
            _ => weapon with { MusouTemperLevel = (byte)(levels[4] - 1) },
        };
        return worn with { TemperDurability = (byte)Full };
    }

    public static string StatName(int stat) => stat switch
    {
        0 => "Attack",
        1 => "Damage",
        2 => "Defense",
        3 => "Life",
        _ => "Musou",
    };
}
