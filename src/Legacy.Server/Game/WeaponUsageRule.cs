using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>The usage a weapon record shows (<see cref="WeaponUsageTestingRule"/>).</summary>
public static class WeaponUsageRule
{
    /// <summary>The usage that earns every point (255 / 51 = 5) and opens Grinding.</summary>
    public const byte Full = 255;

    /// <summary>One modification point per 51 usage.</summary>
    public const int UsagePerPoint = 51;

    private static WeaponUsageTestingRule _rule = WeaponUsageTestingRule.Saved;

    /// <summary>The rule of every record sent afterwards (set once at start).</summary>
    public static void Use(WeaponUsageTestingRule rule) => _rule = rule;

    public static WeaponUsageTestingRule Rule => _rule;

    /// <summary>
    /// The copy as a record shows it: usage 255 under the full rule, else unchanged (the same object); its durability as
    /// <see cref="WeaponDurabilityRule"/> shows it.
    /// </summary>
    public static WeaponInstance Project(WeaponInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        instance = WeaponDurabilityRule.Project(instance);
        return _rule == WeaponUsageTestingRule.Full && instance.Usage != Full ? instance with { Usage = Full } : instance;
    }

    public static byte EffectiveUsage(WeaponInstance instance) =>
        _rule == WeaponUsageTestingRule.Full ? Full : instance.Usage;

    public static int EarnedModificationPoints(WeaponInstance instance) => EffectiveUsage(instance) / UsagePerPoint;

    /// <summary>The usage to save with a new count of used points under the full rule.</summary>
    public static byte SavedUsageFor(WeaponInstance instance, byte usedPoints) =>
        (byte)Math.Min(Full, Math.Max(instance.Usage, UsagePerPoint * usedPoints));
}
