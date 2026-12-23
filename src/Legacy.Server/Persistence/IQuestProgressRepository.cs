using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Persistence;

public enum QuestChangeOutcome
{
    Applied,

    /// <summary>The quest is not in the state the change starts from (or the check refused it): nothing changed.</summary>
    Refused,

    /// <summary>Five quests are active: nothing changed.</summary>
    Full,

    UnknownCharacter,

    /// <summary>The hand-in's reward could not be given (its gold limit or no room for its items or its quest): nothing changed.</summary>
    RewardRefused,
}

/// <summary>The outcome and the record after it (as it is when nothing changed).</summary>
public sealed record QuestChangeResult(QuestChangeOutcome Outcome, CharacterProgress? Progress);

/// <summary>
/// The quests of a character's record (<see cref="CharacterProgress.ActiveQuests"/>, <see cref="CharacterProgress.QuestHistory"/>).
/// </summary>
public interface IQuestProgressRepository
{
    QuestChangeResult TryAcceptOffer(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at, ushort client,
        Func<CharacterProgress, bool> allowed);

    QuestChangeResult TryAbandon(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at);

    QuestChangeResult TryMoveActive(CharacterProgressIdentity identity, ushort questId, int attempt, QuestState state, byte evaluation);

    QuestChangeResult TryHandIn(CharacterProgressIdentity identity, ushort questId, int attempt, DateTimeOffset at,
        string? rewardKey = null, RewardGrant? grant = null);

    /// <summary>The end of a quest battle, one save.</summary>
    QuestChangeResult TryRecordBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor);

    /// <summary>The end of quest 546's battle (no active quest), one save.</summary>
    QuestChangeResult TryRecordItemsBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor);

    /// <summary>The report of quest 546 (5460202's 1114), one save.</summary>
    QuestChangeResult TryReportItems(CharacterProgressIdentity identity, DateTimeOffset at, string rewardKey);
}

/// <summary>
/// Where the quests of a storage's progress records are (<see cref="IQuestProgressRepository"/>); null when it keeps none.
/// </summary>
public static class QuestProgressStore
{
    public static IQuestProgressRepository? Of(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.Quests,
        JsonGameRepository json => json.Quests,
        _ => null,
    };
}
