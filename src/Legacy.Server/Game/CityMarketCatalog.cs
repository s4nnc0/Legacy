namespace Legacy.Server.Game;

/// <summary>Stock of the Market Merchant.</summary>
public static class CityMarketCatalog
{
    public const ushort PurchaseTask = 113;
    public const ushort SellItemsTask = 117;

    /// <summary>
    /// Item types a character may hold: the Sell Items catalog always carries exactly 110 item slots (5 for Gems, task 225).
    /// </summary>
    public const byte ItemTypeCapacity = 110;

    /// <summary>Stack maximum sent for ids above 5.</summary>
    public const byte StackMaximum = 5;

    public const int SellDivisor = 10;

    private static readonly uint[] TierPrices = [200, 400, 600, 800];

    public sealed record Offer(ushort ItemId, string Name, byte Tier)
    {
        public uint UnitPrice => TierPrices[Tier];
        public uint SellPrice => UnitPrice / SellDivisor;
    }

    public static IReadOnlyList<Offer> Merchant { get; } =
    [
        new(6, "Fire Orb", 1),
        new(7, "Inferno Orb", 3),
        new(8, "Ice Orb", 1),
        new(9, "Blizzard Orb", 3),
        new(10, "Vorpal Orb", 1),
        new(11, "True Vorpal Orb", 3),
        new(12, "Wind Orb", 1),
        new(13, "Tornado Orb", 3),
        new(14, "Lightning Orb", 1),
        new(15, "Blitz Orb", 3),
        new(16, "Speed Scroll", 2),
        new(18, "Wind Scroll", 2),
        new(20, "Tiger Amulet", 1),
        new(21, "Claw Amulet", 2),
        new(22, "Peacock Amulet", 0),
        new(23, "Feather Amulet", 1),
        new(24, "Dragon Amulet", 0),
        new(25, "Scale Amulet", 1),
        new(26, "Tortoise Amulet", 0),
        new(27, "Shell Amulet", 1),
        new(32, "Storm Card", 0),
        new(33, "Hurricane Card", 1),
        new(36, "Tiger Fur", 2),
        new(44, "Hua Tuo's Journal", 0),
        new(45, "Elixir", 0),
        new(46, "Herbal Elixir", 2),
        new(47, "Aged Wine", 0),
        new(48, "Remedy", 2),
        new(52, "Large Flask", 1),
        new(53, "Storage Flask", 2),
        new(58, "Enchanted Mirror", 1),
        new(59, "Rain Amulet", 1),
        new(60, "Time Scroll", 2),
        new(64, "Thermal Scroll", 2),
        new(65, "Crystalline Scroll", 2),
        new(66, "Blitz Scroll", 2),
        new(67, "Stone Belt", 0),
        new(68, "Granite Belt", 1),
        new(69, "Herbal Tea", 0),
        new(75, "Ginseng", 2),
        new(289, "Vorpal Ward", 2),
        new(290, "Wind Ward", 2),
    ];

    public static int StackMaximumOf(ushort itemId) => itemId is >= 1 and <= 5 ? 50 : StackMaximum;

    public static bool TryFind(ushort itemId, out Offer offer)
    {
        if (LoomDyes.Active && LoomDyes.TryFind(itemId, out offer)) return true;
        offer = Merchant.FirstOrDefault(candidate => candidate.ItemId == itemId)!;
        return offer is not null;
    }
}
