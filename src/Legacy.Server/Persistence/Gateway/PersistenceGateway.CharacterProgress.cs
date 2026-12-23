using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>
/// The progress records through the layer (<see cref="ICharacterProgressRepository"/>, <see cref="CharacterProgressStore"/>): the storage's
/// own records, each call the storage's own.
/// </summary>
public sealed partial class PersistenceGateway
{
    private ProgressThroughLayer? _progress;

    internal ICharacterProgressRepository? Progress =>
        CharacterProgressStore.Of(_inner) is { } inner ? _progress ??= new ProgressThroughLayer(this, inner) : null;

    private sealed class ProgressThroughLayer(PersistenceGateway layer, ICharacterProgressRepository inner) : ICharacterProgressRepository
    {
        public CharacterProgress? GetProgress(int accountId, int characterId)
        {
            using var request = layer.Barrier(characterId);
            return inner.GetProgress(accountId, characterId);
        }

        public CharacterProgress? EnsureProgress(CharacterProgressIdentity identity) => inner.EnsureProgress(identity);

        public RewardResult TryApplyReward(CharacterProgressIdentity identity, string rewardKey, RewardGrant grant)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return layer.Trade(nameof(TryApplyReward), identity.CharacterId, () => inner.TryApplyReward(identity, rewardKey, grant));
        }

        public QuestAcceptResult TryAcceptQuest(CharacterProgressIdentity identity, ushort questId, DateTimeOffset acceptedAt)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryAcceptQuest(identity, questId, acceptedAt);
        }
    }
}
