using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal IReadOnlyList<GearColourLine> GearColours() => GearDyeStore.Colours(_inner);

    internal GearDyeResult ApplyGearDye(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(ApplyGearDye), characterId,
                () => GearDyeStore.Apply(_inner, accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant));
        }
        finally
        {
            Drop(characterId);
        }
    }

    /// <summary>The attempt with its gold (the Communal Loom's 296), the same trade of the town panels.</summary>
    internal GearDyeResult ApplyGearDye(int accountId, int characterId, DateTimeOffset characterCreatedAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken, ushort grant, long gold)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(ApplyGearDye), characterId,
                () => GearDyeStore.Apply(_inner, accountId, characterId, characterCreatedAt, catalogId, expected, updated, taken, grant, gold));
        }
        finally
        {
            Drop(characterId);
        }
    }
}
