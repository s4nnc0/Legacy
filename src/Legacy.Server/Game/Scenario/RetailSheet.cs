using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The economy and the capacities of a new character's sheet under <see cref="Configuration.ProgressionTestingRule.Retail"/>, in one place:
/// every hook of the progression that gives a start or a limit reads it.
/// </summary>
public static class RetailSheet
{
    /// <summary>A new character's gold.</summary>
    public const long Gold = 0;

    /// <summary>A new character's Legacy Points: 0.</summary>
    public const long LegacyPoints = 0;

    /// <summary>The most Legacy Points a character holds.</summary>
    public const long LegacyPointsCeiling = 10_000;

    /// <summary>The most of one item without storage furniture: 9.</summary>
    public const byte StackMaximum = 9;

    /// <summary>Gems 1..5: 50, fixed by the client.</summary>
    public const byte GemStackMaximum = ItemStacks.GemMaximum;

    /// <summary>Ore 174: 255, fixed by the client.</summary>
    public const int OreStackMaximum = HouseForge.OreMaximum;

    /// <summary>The weapons of the one Armory of a new character's House (table 1 row 4, byte +4).</summary>
    public const int ArmoryWeapons = ClientWeaponCatalog.ArmoryStorageCapacity;

    /// <summary>A new character's economy: <see cref="Gold"/>, <see cref="LegacyPoints"/> and no item, so no gem and no Ore.</summary>
    public static CharacterEconomy Economy { get; } = new(Gold, Array.Empty<ItemStack>()) { LegacyPoints = LegacyPoints };

    /// <summary>
    /// The start line of testing.itemStacks under retail: the sheet's stacks; <paramref name="rule"/>, the configuration's (five, the
    /// default, since retail refuses another), is not in force.
    /// </summary>
    public static string ItemStacksStartLine(ItemStacksTestingRule rule) =>
        $"Item stacks: retail (testing.progression retail; the rule {rule} is not in force: {StackMaximum} of an item without storage " +
        $"furniture, gems {GemStackMaximum}, Ore {OreStackMaximum}; the Merchant's and the Antiques Dealer's catalogs, Sell Items and the " +
        $"Broker's item listing send {StackMaximum} and the purchases are checked against it; the item shelves and Battle Preparations " +
        $"show it (the Gems shelf {GemStackMaximum}) over {RetailHouse.ItemTypes} item types, the new House's).";

    public static string WalletStartLine(TestWalletTestingRule rule) =>
        $"Test wallet: {rule} (testing.progression retail: the saved gold and Legacy Points; a new character starts with " +
        $"{Gold} gold, {LegacyPoints} Legacy Points and no item, so no Ore; one Armory holds {ArmoryWeapons} weapons; the command " +
        $"points-grant gives a character Legacy Points for tests, at most {LegacyPointsCeiling}).";
}
