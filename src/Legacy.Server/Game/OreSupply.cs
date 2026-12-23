using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class OreSupply
{
    /// <summary>
    /// The client's Ore wall: every Ore count of a list is a u8, the Antiques Dealer's row locks at 255 and caps a purchase at 255 − held.
    /// </summary>
    public const byte Held = byte.MaxValue;

    /// <summary>The Character panel's Ore in 03:12.</summary>
    public const int CharacterInfoOffset = 45;

    private static volatile OresTestingRule _rule = OresTestingRule.Off;

    private static readonly Predicate<ItemStack> IsOre = item => item?.ItemId == ForgeRules.Ore;

    public static OresTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool Infinite => _rule == OresTestingRule.Infinite;

    public static void Use(OresTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.ores must be off or infinite; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>Leaves Ore 174 out of an attempt's items; the orb, the scroll and the dye stay.</summary>
    public static void LeaveOut(List<ItemStack> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        items.RemoveAll(IsOre);
    }

    /// <summary>
    /// The charge without Ore 174 (the gold, the Legacy Points and every other item stay); the same charge when it has none.
    /// </summary>
    public static WeaponServiceCharge Without(WeaponServiceCharge charge)
    {
        ArgumentNullException.ThrowIfNull(charge);
        return charge.Items.Any(item => item?.ItemId == ForgeRules.Ore)
            ? charge with { Items = [.. charge.Items.Where(item => item?.ItemId != ForgeRules.Ore)] }
            : charge;
    }

    /// <summary>The start line of testing.ores.</summary>
    public static string StartLine(OresTestingRule rule, ForgeTestingRule forge, GrindingTestingRule grinding, BlacksmithTestingRule blacksmith,
        LoomTestingRule loom) =>
        $"Ores: {rule} (" + (rule == OresTestingRule.Infinite
            ? "the House Forge 291, the Antiques Dealer's Ore 292, Expert Grinding 383, Elemental Repair 320, the House Loom 288 and " +
              $"its Dye 287 send {Held} Ore, the client's wall, as the Character panel's Ore does under testing.characterInfo gold; " +
              "an attempt takes no Ore and its result names the attempt's Ore; the Ore list of the Antiques Dealer is full and " +
              "sells none; the saved Ore stays as it is" +
              (forge == ForgeTestingRule.Off && grinding == GrindingTestingRule.Off && !blacksmith.HasFlag(BlacksmithTestingRule.Repair) &&
               loom == LoomTestingRule.Off
                  ? "; no effect: testing.forge, testing.grinding, the Blacksmith's repair and testing.loom are off"
                  : "")
            : "the saved Ore") + ").";
}
