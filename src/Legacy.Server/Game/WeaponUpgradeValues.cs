using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class WeaponUpgradeValues
{
    public static WeaponInstance Project(WeaponInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var rule = ArenaProtocol.TemperRule;
        if (rule == TemperTestingRule.Off)
            return instance;
        var projected = instance;
        Span<byte> rises = stackalloc byte[5];
        if (instance is { AttackTemperAdjustment: 0, DamageTemperAdjustment: 0, DefenseTemperAdjustment: 0, LifeTemperAdjustment: 0,
                MusouTemperAdjustment: 0 } && BattleWeaponStats.TryGetRises(instance.CatalogId, rises))
            projected = projected with
            {
                AttackTemperAdjustment = rises[0],
                DamageTemperAdjustment = rises[1],
                DefenseTemperAdjustment = rises[2],
                LifeTemperAdjustment = rises[3],
                MusouTemperAdjustment = rises[4],
            };
        if (rule == TemperTestingRule.Spread && instance.UsedTemperPoints == 0)
        {
            var (life, musou, attack, damage, defense) = WeaponTemperRecord.SpreadCapacity(instance.MaximumTemperCapacity);
            projected = projected with
            {
                LifeTemperLevel = life,
                MusouTemperLevel = musou,
                AttackTemperLevel = attack,
                DamageTemperLevel = damage,
                DefenseTemperLevel = defense,
            };
        }
        if (WeaponTemperFill.On && rule == TemperTestingRule.Spread && instance.UsedTemperPoints > 0) projected = WeaponTemperFill.Project(projected, instance);
        return projected;
    }

    /// <summary>
    /// The catalog's rises for a copy whose five upgrade values are all 0 (as <see cref="Project"/>), without the spread levels.
    /// </summary>
    public static WeaponInstance ProjectRises(WeaponInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (ArenaProtocol.TemperRule == TemperTestingRule.Off)
            return instance;
        Span<byte> rises = stackalloc byte[5];
        return instance is { AttackTemperAdjustment: 0, DamageTemperAdjustment: 0, DefenseTemperAdjustment: 0, LifeTemperAdjustment: 0,
                MusouTemperAdjustment: 0 } && BattleWeaponStats.TryGetRises(instance.CatalogId, rises)
            ? instance with
            {
                AttackTemperAdjustment = rises[0],
                DamageTemperAdjustment = rises[1],
                DefenseTemperAdjustment = rises[2],
                LifeTemperAdjustment = rises[3],
                MusouTemperAdjustment = rises[4],
            }
            : instance;
    }
}
