using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;
using Legacy.Server.World;

namespace Legacy.Server.Persistence;

/// <summary>Purchase one new stored House row in the same storage transaction as its Legacy Points debit.</summary>
internal static class FurniturePurchaseStore
{
    internal enum Status { Purchased, UnknownCharacter, Invalid, Full, NoAP, Unsupported }
    internal sealed record Result(Status Outcome, CharacterEconomy? Economy);

    internal static bool Supports(IGameRepository repository) => repository switch
    {
        JsonGameRepository or PostgresGameRepository => true,
        PersistenceGateway gateway => gateway.HoldsFurnitureShop,
        _ => false,
    };

    internal static Result Buy(IGameRepository repository, int account, int character, DateTimeOffset created,
        Scene house, ushort template) => repository switch
    {
        JsonGameRepository json => json.BuyFurniture(account, character, created, house, template),
        PostgresGameRepository postgres => postgres.BuyFurniture(account, character, created, house, template),
        PersistenceGateway gateway => gateway.BuyFurniture(account, character, created, house, template),
        _ => new(Status.Unsupported, null),
    };
}
