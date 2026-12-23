using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The Loom's lines through the layer (<see cref="GearCraftStore"/>).</summary>
public sealed partial class PersistenceGateway
{
    internal bool HoldsGearCrafts => GearCraftStore.Supports(_inner);

    internal IReadOnlyList<GearCraftLine> GearCraftsOf(int accountId, int characterId) =>
        GearCraftStore.Of(_inner, accountId, characterId);

    internal GearCraftResult ApplyGearCraft(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(ApplyGearCraft), characterId,
                () => GearCraftStore.Apply(_inner, accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken));
        }
        finally
        {
            Drop(characterId);
        }
    }

    /// <summary>The attempt with its gold (the Communal Loom's 297), the same trade of the town panels.</summary>
    internal GearCraftResult ApplyGearCraft(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, long gold)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(ApplyGearCraft), characterId,
                () => GearCraftStore.Apply(_inner, accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, gold));
        }
        finally
        {
            Drop(characterId);
        }
    }
}
