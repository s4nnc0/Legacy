using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal bool HoldsTailorGear => TailorGearStore.Supports(_inner);

    internal ushort[][] ReadTailorGear(CharacterProgressIdentity identity, ClientGearCatalog catalog) =>
        _inner switch
        {
            JsonGameRepository json => json.ReadTailorGear(identity, catalog),
            PostgresGameRepository postgres => postgres.ReadTailorGear(identity, catalog),
            PersistenceGateway gateway => gateway.ReadTailorGear(identity, catalog),
            _ => throw new InvalidOperationException("Storage does not support owned Tailor gear."),
        };

    internal TailorGearStore.Result BuyTailorGear(CharacterProgressIdentity identity, ushort id, ClientGearCatalog catalog, uint price)
    {
        Admit();
        using var request = Barrier(identity.CharacterId);
        try
        {
            return Trade(nameof(BuyTailorGear), identity.CharacterId,
                () => TailorGearStore.Take(_inner, identity, id, catalog, price));
        }
        finally
        {
            Drop(identity.CharacterId);
        }
    }

    /// <summary>
    /// The Wardrobe's action with owned gear through the layer, as its UpdateCharacterEquipment: after the character's queued results, the
    /// record dropped after it.
    /// </summary>
    internal Character? WearTailorGear(CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds, ClientGearCatalog catalog)
    {
        if (_inner is JsonGameRepository)
            return Spoils?.TryWearOwned(identity, equipmentIds);
        Admit();
        using var request = Barrier(identity.CharacterId);
        try
        {
            return TailorGearStore.Wear(_inner, identity, equipmentIds, catalog);
        }
        finally
        {
            Drop(identity.CharacterId);
        }
    }
}
