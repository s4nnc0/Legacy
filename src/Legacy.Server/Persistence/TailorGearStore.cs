using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>Owned Tailor gear.</summary>
internal static class TailorGearStore
{
    internal enum Outcome { Bought, UnknownCharacter, AlreadyOwned, Full, InsufficientGold, InvalidGear, Unsupported }

    internal sealed record Result(Outcome Status, CharacterEconomy? Economy);

    internal static bool Supports(IGameRepository repository) => repository switch
    {
        JsonGameRepository or PostgresGameRepository => true,
        PersistenceGateway gateway => gateway.HoldsTailorGear,
        _ => false,
    };

    internal static bool Active(IGameRepository repository) =>
        TailorGearPreview.Enabled && !ProgressionRules.Retail && Supports(repository);

    internal static ushort[][] Groups(IGameRepository repository, Character character, ClientGearCatalog catalog) =>
        repository switch
        {
            JsonGameRepository json => json.ReadTailorGear(CharacterProgressIdentity.Of(character), catalog),
            PostgresGameRepository postgres => postgres.ReadTailorGear(CharacterProgressIdentity.Of(character), catalog),
            PersistenceGateway gateway => gateway.ReadTailorGear(CharacterProgressIdentity.Of(character), catalog),
            _ => throw new InvalidOperationException("Storage does not support owned Tailor gear."),
        };

    // The current outfit and the saved owned pieces, nothing else (a Loom line alone is no piece).
    internal static ushort[][] Collect(Character character, IEnumerable<OwnedGearPiece?>? owned, ClientGearCatalog catalog)
    {
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new List<ushort>[ClientGearCatalog.GroupCount];
        for (var part = 0; part < groups.Length; part++) groups[part] = [];
        void Add(int part, ushort id)
        {
            if (id != 0 && part >= 0 && part < groups.Length &&
                catalog.IsWearable(id, (ClientGearCategory)part, character.Gender) &&
                !groups[part].Contains(id))
                groups[part].Add(id);
        }
        for (var part = 0; part < groups.Length; part++) Add(part, worn[part]);
        foreach (var piece in owned ?? [])
            if (piece is not null) Add(piece.Part, piece.CatalogId);
        return groups.Select(group => group.ToArray()).ToArray();
    }

    internal static Result Buy(IGameRepository repository, CharacterProgressIdentity identity, ushort id,
        ClientGearCatalog catalog) => Take(repository, identity, id, catalog, TailorGearPreview.Price);

    /// <summary>A piece the character made (the Loom's Sew): owned as a bought one is, without a price.</summary>
    internal static Result Keep(IGameRepository repository, CharacterProgressIdentity identity, ushort id,
        ClientGearCatalog catalog) => Take(repository, identity, id, catalog, 0);

    internal static Result Take(IGameRepository repository, CharacterProgressIdentity identity, ushort id,
        ClientGearCatalog catalog, uint price) => repository switch
    {
        JsonGameRepository json => json.BuyTailorGear(identity, id, catalog, price),
        PostgresGameRepository postgres => postgres.BuyTailorGear(identity, id, catalog, price),
        PersistenceGateway gateway => gateway.BuyTailorGear(identity, id, catalog, price),
        _ => new(Outcome.Unsupported, null),
    };

    internal static Character? Wear(IGameRepository repository, CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds,
        ClientGearCatalog catalog) => repository switch
    {
        PostgresGameRepository postgres => postgres.WearTailorGear(identity, equipmentIds, catalog),
        PersistenceGateway gateway => gateway.WearTailorGear(identity, equipmentIds, catalog),
        _ => SpoilsStore.Of(repository)?.TryWearOwned(identity, equipmentIds),
    };
}
