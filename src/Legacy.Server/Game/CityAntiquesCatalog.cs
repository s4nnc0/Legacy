namespace Legacy.Server.Game;

public static class CityAntiquesCatalog
{
    public const ushort ItemsTask = 123;
    public const ushort GemsTask = 226;
    public const ushort AntiquesDealerRole = 5;

    public sealed record Offer(ushort ItemId, string Name, uint Price);

    public static IReadOnlyList<Offer> Items { get; } =
    [
        new(30, "Craftsman's Sash", 15),
        new(31, "Blacksmith's Sash", 30),
        new(34, "Seven Star Sash", 60),
        new(38, "Buddhist Scriptures", 30),
        new(39, "Confucian Classics", 75),
        new(54, "Chun Qiu Annals", 30),
        new(55, "Warring States", 100),
        new(56, "Warrior's Scroll", 30),
        new(241, "Large Dim Sum", 30),
        new(243, "Mystical Potion", 30),
        new(245, "Pearl Powder", 60),
        new(246, "Ginger Potion", 60),
        new(247, "Submission Remedy", 25),
        new(248, "Wild Beast Remedy", 25),
        new(428, "Noble Visa", 250),
        new(570, "Guard Tenets", 59),
        new(595, "Rain Drop", 120),
        new(596, "Lapis Lazuli Stone", 120),
        new(597, "Pointed Crystal", 120),
        new(679, "True Crafting Sphere", 60),
        new(760, "Palm Tree sprout", 20),
        new(761, "Willow sprout", 20),
        new(762, "Peach sprout", 20),
        new(763, "Weeping Plum sprout", 20),
        new(764, "Chinese Peony sprout", 20),
        new(765, "Bellflowers sprout", 20),
        new(766, "Iris sprout", 20),
        new(767, "Sunflower sprouts", 20),
        new(768, "Lily sprout", 20),
        new(769, "Tree Peony sprout", 20),
        new(770, "Strawberry sprout", 20),
        new(771, "Lantern plant sprout", 20),
        new(772, "Fertilizer", 30),
        new(806, "Quiet Growth Tea", 30),
        new(807, "Quiet Growth Tea+1", 100),
        new(810, "Mulch", 30),
    ];

    public static IReadOnlyList<Offer> Gems { get; } =
    [
        new(1, "Ruby", 59),
        new(2, "Jade", 59),
        new(3, "Blue Orb", 59),
        new(4, "Yellow Orb", 59),
        new(5, "Amber", 59),
    ];

    public static IReadOnlyList<Offer>? StockOf(ushort task) => task switch
    {
        ItemsTask => Items,
        GemsTask => Gems,
        _ => null,
    };

    public static int StackMaximumOf(ushort itemId) => CityMarketCatalog.StackMaximumOf(itemId);

    public static bool TryFind(ushort task, ushort itemId, out Offer offer)
    {
        offer = StockOf(task)?.FirstOrDefault(candidate => candidate.ItemId == itemId)!;
        return offer is not null;
    }
}
