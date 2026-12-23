using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    private QuestsThroughLayer? _quests;

    internal IQuestProgressRepository? Quests =>
        QuestProgressStore.Of(_inner) is { } inner ? _quests ??= new QuestsThroughLayer(this, inner) : null;

    private sealed class QuestsThroughLayer(PersistenceGateway layer, IQuestProgressRepository inner) : IQuestProgressRepository
    {
        public QuestChangeResult TryAcceptOffer(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at, ushort client,
            Func<CharacterProgress, bool> allowed)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryAcceptOffer(identity, questId, at, client, allowed);
        }

        public QuestChangeResult TryAbandon(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryAbandon(identity, questId, at);
        }

        public QuestChangeResult TryMoveActive(CharacterProgressIdentity identity, ushort questId, int attempt, QuestState state, byte evaluation)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryMoveActive(identity, questId, attempt, state, evaluation);
        }

        public QuestChangeResult TryHandIn(CharacterProgressIdentity identity, ushort questId, int attempt, DateTimeOffset at,
            string? rewardKey = null, RewardGrant? grant = null)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return grant is null
                ? inner.TryHandIn(identity, questId, attempt, at)
                : layer.Trade(nameof(TryHandIn), identity.CharacterId, () => inner.TryHandIn(identity, questId, attempt, at, rewardKey, grant));
        }

        public QuestChangeResult TryRecordBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryRecordBattle(identity, record, honor);
        }

        public QuestChangeResult TryRecordItemsBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryRecordItemsBattle(identity, record, honor);
        }

        public QuestChangeResult TryReportItems(CharacterProgressIdentity identity, DateTimeOffset at, string rewardKey)
        {
            using var request = layer.Barrier(identity.CharacterId);
            return inner.TryReportItems(identity, at, rewardKey);
        }
    }
}
