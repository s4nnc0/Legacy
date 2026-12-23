using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static class ArmorySlots
{
    /// <summary>The records a list carries before its 0x48 end mark: the decoders' 72 less one.</summary>
    public const int MaximumCapacity = ClientWeaponCatalog.ArmoryWireCapacity - 1;

    private static volatile ArmorySlotsTestingRule _rule = ArmorySlotsTestingRule.Four;

    public static ArmorySlotsTestingRule Rule => _rule;

    /// <summary>Whether the lists and the weapon service take <see cref="Capacity"/> instead of their own 4.</summary>
    public static bool Active => _rule != ArmorySlotsTestingRule.Four;

    /// <summary>The weapons a character holds: <see cref="MaximumCapacity"/> under max, else the Armory's 4.</summary>
    public static int Capacity => _rule == ArmorySlotsTestingRule.Max ? MaximumCapacity : ClientWeaponCatalog.ArmoryStorageCapacity;

    public static void Use(ArmorySlotsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.armorySlots has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    /// <summary>The start line of a defined rule.</summary>
    public static string StartLine(ArmorySlotsTestingRule rule) => rule == ArmorySlotsTestingRule.Max
        ? $"Armory slots: Max (every character holds up to {MaximumCapacity} weapons, the client's 72 list records less the 0x48 end mark: " +
          $"a Temper, Modify or Forge of the arsenal copy keeps it while fewer than {MaximumCapacity} weapons are held; the retail Armory, " +
          $"Main Commands Weapons, the Broker's List Weapons, Lock 322, Battle Preparations and the Campaign room list up to " +
          $"{MaximumCapacity} copies; the Armory, Blacksmith and Forge lists show {MaximumCapacity} as their capacity; this replaces the " +
          $"{ClientWeaponCatalog.ArmoryStorageCapacity} of the Arsenal Temper and Broker List Weapons lines)."
        : $"Armory slots: Four ({ClientWeaponCatalog.ArmoryStorageCapacity} weapons, the one Armory of a new character's House).";
}
