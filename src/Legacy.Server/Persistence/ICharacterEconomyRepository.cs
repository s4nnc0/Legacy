using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public interface ICharacterEconomyRepository
{
    /// <summary>The character's balance and items, or null when the character does not exist.</summary>
    CharacterEconomy? GetEconomy(int accountId, int characterId);

    /// <summary>Buys every line or nothing.</summary>
    ItemPurchaseResult PurchaseItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity);

    ItemPurchaseResult PurchaseItemsWithLegacyPoints(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity);

    /// <summary>Sells every line or nothing: each item must be held in the requested quantity.</summary>
    ItemSaleResult SellItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemSaleLine> lines);
}
