using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class WeaponDurabilityRule
{
    private static WeaponDurabilityTestingRule _rule = WeaponDurabilityTestingRule.Raw;

    /// <summary>The rule of every record sent afterwards (set once at start).</summary>
    public static void Use(WeaponDurabilityTestingRule rule) => _rule = rule;

    public static WeaponDurabilityTestingRule Rule => _rule;

    /// <summary>The copy as a record shows it: full durability under the full rule, else unchanged (the same object).</summary>
    public static WeaponInstance Project(WeaponInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_rule == WeaponDurabilityTestingRule.Raw)
            return instance;
        var elemental = instance.ElementType != 0 ? WeaponInstance.MaximumDurability : instance.ElementalDurability;
        // Wear shows the saved durability; a stored 0 is a copy that never wore (WeaponWear.DurabilityOf).
        var temper = instance.ChiDegraded ? (byte)0 :
            _rule == WeaponDurabilityTestingRule.Wear ? (byte)WeaponWear.DurabilityOf(instance) : WeaponInstance.MaximumDurability;
        return instance.TemperDurability == temper && instance.ElementalDurability == elemental
            ? instance
            : instance with { TemperDurability = temper, ElementalDurability = elemental };
    }
}
