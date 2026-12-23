namespace Legacy.Server.Domain;

/// <summary>An owned stack of an item definition: the row index of table 6 in LoadData/4003/0000.bin.</summary>
public sealed record ItemStack(ushort ItemId, int Quantity);

/// <summary>Gold, Legacy Points and stackable items of one character.</summary>
public sealed record CharacterEconomy(long Gold, IReadOnlyList<ItemStack> Items)
{
    /// <summary>Balance of a character that has never traded.</summary>
    public const long StartingGold = 4903;

    /// <summary>The client keeps gold in a 32-bit field; balances stay below int.MaxValue.</summary>
    public const long MaximumGold = int.MaxValue;

    /// <summary>Legacy Points of a character that has never paid with them.</summary>
    public const long StartingLegacyPoints = 10_000;

    public long LegacyPoints { get; init; } = StartingLegacyPoints;

    public static CharacterEconomy Starting { get; } = new(StartingGold, Array.Empty<ItemStack>());

    public int QuantityOf(ushort itemId) => Items.FirstOrDefault(item => item.ItemId == itemId)?.Quantity ?? 0;

    public int OccupiedItemTypes => Items.Count(item => item.Quantity > 0);
}

/// <summary>One requested row of an item purchase with the server's own price and stack limit.</summary>
public sealed record ItemPurchaseLine(ushort ItemId, int Quantity, long UnitPrice, int StackMaximum);

public enum ItemPurchaseOutcome
{
    Purchased,
    UnknownCharacter,
    InsufficientGold,
    StackLimit,
    InventoryChanged,
    InsufficientLegacyPoints,
}

public sealed record ItemPurchaseResult(ItemPurchaseOutcome Outcome, CharacterEconomy? Economy);

/// <summary>One requested row of an item sale with the server's own buy-back price.</summary>
public sealed record ItemSaleLine(ushort ItemId, int Quantity, long UnitPrice);

public enum ItemSaleOutcome
{
    Sold,
    UnknownCharacter,
    NotEnoughItems,
    InventoryChanged,
}

public sealed record ItemSaleResult(ItemSaleOutcome Outcome, CharacterEconomy? Economy);
