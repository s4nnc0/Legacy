using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    private SpoilsThroughLayer? _spoils;

    internal ISpoilsRepository? Spoils =>
        SpoilsStore.Of(_inner) is { } inner ? _spoils ??= new SpoilsThroughLayer(this, inner) : null;

    private sealed class SpoilsThroughLayer(PersistenceGateway layer, ISpoilsRepository inner) : ISpoilsRepository
    {
        public SpoilsResult TrySettle(CharacterProgressIdentity identity, string key,
            Func<QuestBattleRecord, CharacterProgress, CharacterEconomy, Character, SpoilsGrant> decide)
        {
            using var request = layer.Barrier(identity.CharacterId);
            try
            {
                return layer.Trade(nameof(TrySettle), identity.CharacterId, () => inner.TrySettle(identity, key, decide));
            }
            finally
            {
                // The settlement can change the character's weapons and gear (the Armory and Wardrobe of the next 035B and task 140 / 144).
                layer.Drop(identity.CharacterId);
            }
        }

        public Character? TryWearOwned(CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds)
        {
            // The Wardrobe's action as the layer's UpdateCharacterEquipment: after the queued results, the record dropped after it.
            layer.Admit();
            using var request = layer.Barrier(identity.CharacterId);
            try
            {
                return inner.TryWearOwned(identity, equipmentIds);
            }
            finally
            {
                layer.Drop(identity.CharacterId);
            }
        }

        public SpoilsResult TrySettleItems(CharacterProgressIdentity identity, string key, Func<CharacterProgress, CharacterEconomy, SpoilsGrant> decide)
        {
            using var request = layer.Barrier(identity.CharacterId);
            try
            {
                return layer.Trade(nameof(TrySettleItems), identity.CharacterId, () => inner.TrySettleItems(identity, key, decide));
            }
            finally
            {
                layer.Drop(identity.CharacterId);
            }
        }
    }
}
