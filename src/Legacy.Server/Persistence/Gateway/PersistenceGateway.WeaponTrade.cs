namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    public WeaponTradeResult TradeWeapons(int accountId, int characterId, DateTimeOffset characterCreatedAt, WeaponTrade trade)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(TradeWeapons), characterId,
                () => _arsenal.TradeWeapons(accountId, characterId, characterCreatedAt, trade));
        }
        finally
        {
            Drop(characterId);
        }
    }
}
