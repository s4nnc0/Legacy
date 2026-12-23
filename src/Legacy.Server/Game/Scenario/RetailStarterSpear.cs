using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The Bronze Spear (catalog 73, Level 1) the Instructor gives a new character under
/// <see cref="Configuration.ProgressionTestingRule.Retail"/>, in one place: every hook of the progression that creates the starter weapon
/// reads it.
/// </summary>
public static class RetailStarterSpear
{
    /// <summary>Bronze Spear, LoadData/4002/00000002.bin row 73 (class 7, rank byte 0 = Level 1).</summary>
    public const ushort CatalogId = CharacterDefaults.FirstBattleStarterWeaponCatalogId;

    public const byte TemperCapacity = 11;

    public const byte AttackTemper = 2, DamageTemper = 1, DefenseTemper = 2, LifeTemper = 0, MusouTemper = 0;

    public const byte AttackUpgrade = 20, DamageUpgrade = 20, DefenseUpgrade = 31, LifeUpgrade = 30, MusouUpgrade = 18;

    public const byte Emblem1 = 2;

    public const byte Emblem6 = 1;

    /// <summary>The full Temper Durability bar.</summary>
    public const byte TemperDurability = WeaponInstance.MaximumDurability;

    /// <summary>The copy, with the instance id <paramref name="id"/>.</summary>
    public static WeaponInstance Create(int id) => new WeaponInstance(id, CatalogId, TemperCapacity)
    {
        AttackTemperAdjustment = AttackUpgrade,
        DamageTemperAdjustment = DamageUpgrade,
        DefenseTemperAdjustment = DefenseUpgrade,
        LifeTemperAdjustment = LifeUpgrade,
        MusouTemperAdjustment = MusouUpgrade,
        AttackTemperLevel = AttackTemper,
        DamageTemperLevel = DamageTemper,
        DefenseTemperLevel = DefenseTemper,
        LifeTemperLevel = LifeTemper,
        MusouTemperLevel = MusouTemper,
        Emblem1Override = Emblem1,
        Emblem6Override = Emblem6,
        TemperDurability = TemperDurability,
    }.Validate();

    /// <summary>The copy's line: what the client draws for it.</summary>
    public static string Describe(WeaponInstance copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return $"catalog {copy.CatalogId}, Temper {copy.UsedTemperPoints}/{copy.MaximumTemperCapacity} (Attack {copy.AttackTemperLevel}, " +
            $"Damage {copy.DamageTemperLevel}, Defense {copy.DefenseTemperLevel}, Life {copy.LifeTemperLevel}, Musou {copy.MusouTemperLevel}), " +
            $"upgrade values {copy.AttackTemperAdjustment}/{copy.DamageTemperAdjustment}/{copy.DefenseTemperAdjustment}/" +
            $"{copy.LifeTemperAdjustment}/{copy.MusouTemperAdjustment}, Emblem 1 {Battle.WeaponEmblems.NameOf(copy.Emblem1Override)}, Emblem 6 " +
            $"{Battle.WeaponEmblems.NameOf(copy.Emblem6Override)}, " +
            $"Temper Durability {copy.TemperDurability}";
    }
}
