using Legacy.Server.World;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal bool HoldsFurnitureShop => FurniturePurchaseStore.Supports(_inner);

    internal FurniturePurchaseStore.Result BuyFurniture(int account, int character, DateTimeOffset created,
        Scene house, ushort template)
    {
        Admit();
        using var request = Barrier(character);
        try
        {
            return Trade(nameof(BuyFurniture), character,
                () => FurniturePurchaseStore.Buy(_inner, account, character, created, house, template));
        }
        finally { Drop(character); }
    }
}
