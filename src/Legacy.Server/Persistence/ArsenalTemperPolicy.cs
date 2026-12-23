using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Persistence;

/// <summary>
/// <see cref="ArsenalTemperTestingRule"/>, read by both repositories inside the weapon service's save or transaction (set once at start,
/// before the first Temper).
/// </summary>
public static class ArsenalTemperPolicy
{
    private static volatile ArsenalTemperTestingRule _rule = ArsenalTemperTestingRule.Lost;

    public static ArsenalTemperTestingRule Rule => _rule;

    /// <summary>Whether a copy changed by a weapon service stops being the arsenal copy.</summary>
    public static bool Keeps => _rule == ArsenalTemperTestingRule.Keep;

    public static void Use(ArsenalTemperTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.arsenalTemper has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    public static bool HasRoom(int weaponCount) => weaponCount < ClientWeaponCatalog.ArmoryStorageCapacity;
}
