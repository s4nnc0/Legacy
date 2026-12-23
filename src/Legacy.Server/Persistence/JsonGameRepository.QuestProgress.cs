using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// The quests of the JSON storage's progress records: each change holds the state's lock, saves once, and puts the list back as it was when
/// the save fails.
/// </summary>
public sealed partial class JsonGameRepository
{
    private QuestRecords? _quests;

    /// <summary>This storage's quests.</summary>
    internal IQuestProgressRepository Quests => _quests ??= new QuestRecords(this);

    private sealed class QuestRecords(JsonGameRepository owner) : IQuestProgressRepository
    {
        public QuestChangeResult TryAcceptOffer(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at, ushort client,
            Func<CharacterProgress, bool> allowed)
        {
            CheckQuest(questId);
            ArgumentNullException.ThrowIfNull(allowed);
            return Change(identity, progress =>
            {
                if (progress.ActiveQuests.Any(quest => quest.QuestId == questId) || !allowed(progress))
                    return (QuestChangeOutcome.Refused, progress);
                if (progress.ActiveQuests.Count >= CharacterProgress.MaximumActiveQuests)
                    return (QuestChangeOutcome.Full, progress);
                var attempt = checked(progress.QuestAttempts + 1);
                return (QuestChangeOutcome.Applied, progress with
                {
                    ActiveQuests = Array.AsReadOnly(progress.ActiveQuests
                        .Append(new ActiveQuest(questId, at, QuestState.Accepted, 0, attempt) { Client = client }).ToArray()),
                    QuestAttempts = attempt,
                });
            });
        }

        public QuestChangeResult TryAbandon(CharacterProgressIdentity identity, ushort questId, DateTimeOffset at)
        {
            CheckQuest(questId);
            return Change(identity, progress =>
            {
                if (!progress.ActiveQuests.Any(quest => quest.QuestId == questId && quest.State == QuestState.Accepted))
                    return (QuestChangeOutcome.Refused, progress);
                var entry = progress.QuestHistory.FirstOrDefault(item => item.QuestId == questId) ??
                    new QuestHistoryEntry(questId, QuestHistoryFlags.None, null, 0);
                return (QuestChangeOutcome.Applied, progress with
                {
                    ActiveQuests = Array.AsReadOnly(progress.ActiveQuests.Where(quest => quest.QuestId != questId).ToArray()),
                    QuestHistory = WithEntry(progress.QuestHistory, entry with { RepeatFrom = at }),
                });
            });
        }

        public QuestChangeResult TryMoveActive(CharacterProgressIdentity identity, ushort questId, int attempt, QuestState state, byte evaluation)
        {
            CheckQuest(questId);
            if (state == QuestState.Done ? evaluation is < 2 or > 7 : evaluation != 0)
                throw new ArgumentOutOfRangeException(nameof(evaluation), "Done carries an evaluation 2..7 (E..S); every other state 0.");
            return Change(identity, progress =>
            {
                var at = progress.ActiveQuests.ToList().FindIndex(quest => quest.QuestId == questId && quest.Attempt == attempt);
                if (at < 0 || !Moves(progress.ActiveQuests[at].State, state))
                    return (QuestChangeOutcome.Refused, progress);
                var quests = progress.ActiveQuests.ToArray();
                quests[at] = quests[at] with { State = state, Evaluation = evaluation };
                return (QuestChangeOutcome.Applied, progress with { ActiveQuests = Array.AsReadOnly(quests) });
            });
        }

        public QuestChangeResult TryHandIn(CharacterProgressIdentity identity, ushort questId, int attempt, DateTimeOffset at,
            string? rewardKey = null, RewardGrant? grant = null)
        {
            CheckQuest(questId);
            if (grant is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(rewardKey);
                grant.Check();
            }
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                if (owner.CharacterIndexOf(identity) < 0)
                    return new(QuestChangeOutcome.UnknownCharacter, null);
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : CharacterProgress.Starting(identity);
                var active = progress.ActiveQuests.FirstOrDefault(quest => quest.QuestId == questId && quest.Attempt == attempt);
                if (active is null || active.State is not (QuestState.Done or QuestState.Failed))
                    return new(QuestChangeOutcome.Refused, progress);
                var handedIn = progress with
                {
                    ActiveQuests = Array.AsReadOnly(progress.ActiveQuests.Where(quest => !ReferenceEquals(quest, active)).ToArray()),
                    QuestHistory = active.State == QuestState.Done ? WithEntry(progress.QuestHistory, Reported(progress, active, at)) : progress.QuestHistory,
                };
                var previous = owner._state.CharacterProgress;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(handedIn);
                    if (grant is not null)
                    {
                        // The reward reads the record the hand-in changed and saves both (the lock is the same, re-entered).
                        var reward = owner.Progress.TryApplyReward(identity, rewardKey!, grant);
                        if (reward.Outcome == RewardOutcome.Applied)
                            return new(QuestChangeOutcome.Applied, reward.Progress);
                        if (reward.Outcome != RewardOutcome.AlreadyApplied)
                        {
                            owner._state.CharacterProgress = previous;
                            return new(reward.Outcome == RewardOutcome.UnknownCharacter ? QuestChangeOutcome.UnknownCharacter
                                : QuestChangeOutcome.RewardRefused, progress);
                        }
                    }
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previous;
                    throw;
                }
                return new(QuestChangeOutcome.Applied, ProgressCopy(handedIn));
            }
        }

        public QuestChangeResult TryRecordBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor)
        {
            ArgumentNullException.ThrowIfNull(record);
            CheckQuest(record.QuestId);
            ArgumentException.ThrowIfNullOrWhiteSpace(record.Key);
            if (record.Evaluation is < 2 or > 7)
                throw new ArgumentOutOfRangeException(nameof(record), "A quest battle ends with an evaluation 2..7 (E..S).");
            return Change(identity, progress =>
            {
                var at = progress.ActiveQuests.ToList().FindIndex(quest => quest.QuestId == record.QuestId &&
                    quest.State is QuestState.Accepted or QuestState.Executing);
                if (at < 0 || progress.AppliedRewardKeys.Contains(record.Key, StringComparer.Ordinal))
                    return (QuestChangeOutcome.Refused, progress);
                var quests = progress.ActiveQuests.ToArray();
                quests[at] = quests[at] with { State = QuestState.Done, Evaluation = record.Evaluation };
                var kept = record with { Attempt = quests[at].Attempt, HonorBase = progress.Honor };
                return (QuestChangeOutcome.Applied, progress with
                {
                    ActiveQuests = Array.AsReadOnly(quests),
                    Honor = (uint)Math.Min(uint.MaxValue, (ulong)progress.Honor + honor),
                    AppliedRewardKeys = Array.AsReadOnly(progress.AppliedRewardKeys.Append(record.Key).TakeLast(CharacterProgress.RewardKeysKept).ToArray()),
                    QuestBattles = Array.AsReadOnly((progress.QuestBattles ?? []).Append(kept).TakeLast(QuestBattleRecord.Kept).ToArray()),
                });
            });
        }

        public QuestChangeResult TryRecordItemsBattle(CharacterProgressIdentity identity, QuestBattleRecord record, uint honor)
        {
            ArgumentNullException.ThrowIfNull(record);
            CheckQuest(record.QuestId);
            ArgumentException.ThrowIfNullOrWhiteSpace(record.Key);
            if (record.Evaluation is < 2 or > 7)
                throw new ArgumentOutOfRangeException(nameof(record), "A quest battle ends with an evaluation 2..7 (E..S).");
            return Change(identity, progress =>
            {
                if (progress.ItemsLesson != ItemsLessonState.None || progress.Stage != ScenarioStage.Items546 ||
                    progress.AppliedRewardKeys.Contains(record.Key, StringComparer.Ordinal))
                    return (QuestChangeOutcome.Refused, progress);
                var kept = record with { HonorBase = progress.Honor };
                return (QuestChangeOutcome.Applied, progress with
                {
                    ItemsLesson = ItemsLessonState.Won,
                    Honor = (uint)Math.Min(uint.MaxValue, (ulong)progress.Honor + honor),
                    AppliedRewardKeys = Array.AsReadOnly(progress.AppliedRewardKeys.Append(record.Key).TakeLast(CharacterProgress.RewardKeysKept).ToArray()),
                    QuestBattles = Array.AsReadOnly((progress.QuestBattles ?? []).Append(kept).TakeLast(QuestBattleRecord.Kept).ToArray()),
                });
            });
        }

        public QuestChangeResult TryReportItems(CharacterProgressIdentity identity, DateTimeOffset at, string rewardKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rewardKey);
            return Change(identity, progress =>
            {
                if (progress.ItemsLesson != ItemsLessonState.Won || progress.AppliedRewardKeys.Contains(rewardKey, StringComparer.Ordinal))
                    return (QuestChangeOutcome.Refused, progress);
                const ushort items = 546;
                var grade = (progress.QuestBattles ?? []).LastOrDefault(battle => battle.QuestId == items)?.Evaluation ?? 0;
                var entry = progress.QuestHistory.FirstOrDefault(item => item.QuestId == items) ?? new QuestHistoryEntry(items, QuestHistoryFlags.None, null, 0);
                entry = entry with
                {
                    Flags = entry.Flags | QuestHistoryFlags.Experience | (grade == 7 ? QuestHistoryFlags.HadS : QuestHistoryFlags.None),
                    LastReportedAt = at, Completions = checked(entry.Completions + 1), RepeatFrom = at,
                };
                return (QuestChangeOutcome.Applied, progress with
                {
                    ItemsLesson = ItemsLessonState.Completed,
                    QuestHistory = WithEntry(progress.QuestHistory, entry),
                    Stage = ScenarioStage.Dojo,
                    AppliedRewardKeys = Array.AsReadOnly(progress.AppliedRewardKeys.Append(rewardKey).TakeLast(CharacterProgress.RewardKeysKept).ToArray()),
                });
            });
        }

        /// <summary>The history entry of a Done hand-in.</summary>
        private static QuestHistoryEntry Reported(CharacterProgress progress, ActiveQuest quest, DateTimeOffset at)
        {
            var entry = progress.QuestHistory.FirstOrDefault(item => item.QuestId == quest.QuestId) ??
                new QuestHistoryEntry(quest.QuestId, QuestHistoryFlags.None, null, 0);
            var flags = entry.Flags | QuestHistoryFlags.Experience | (quest.Evaluation == 7 ? QuestHistoryFlags.HadS : QuestHistoryFlags.None);
            return entry with { Flags = flags, LastReportedAt = at, Completions = checked(entry.Completions + 1), RepeatFrom = at };
        }

        private static IReadOnlyList<QuestHistoryEntry> WithEntry(IReadOnlyList<QuestHistoryEntry> history, QuestHistoryEntry entry)
        {
            var list = history.ToList();
            var at = list.FindIndex(item => item.QuestId == entry.QuestId);
            if (at >= 0)
                list[at] = entry;
            else
                list.Add(entry);
            return list.AsReadOnly();
        }

        /// <summary>The moves of an active quest: Accepted ⇄ Executing, Accepted / Executing → Done or Failed.</summary>
        private static bool Moves(QuestState from, QuestState to) => (from, to) switch
        {
            (QuestState.Accepted, QuestState.Executing) or (QuestState.Executing, QuestState.Accepted) => true,
            (QuestState.Accepted or QuestState.Executing, QuestState.Done or QuestState.Failed) => true,
            _ => false,
        };

        /// <summary>One change of a character's record under the lock, saved once when it applies.</summary>
        private QuestChangeResult Change(CharacterProgressIdentity identity,
            Func<CharacterProgress, (QuestChangeOutcome Outcome, CharacterProgress Progress)> change)
        {
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                if (owner.CharacterIndexOf(identity) < 0)
                    return new(QuestChangeOutcome.UnknownCharacter, null);
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : CharacterProgress.Starting(identity);
                var (outcome, updated) = change(progress);
                if (outcome != QuestChangeOutcome.Applied)
                    return new(outcome, progress);
                var previous = owner._state.CharacterProgress;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(updated);
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previous;
                    throw;
                }
                return new(QuestChangeOutcome.Applied, ProgressCopy(updated));
            }
        }

        private static void CheckQuest(ushort questId)
        {
            if (questId is 0 or > CharacterProgress.MaximumQuestId)
                throw new ArgumentOutOfRangeException(nameof(questId), $"A quest id is 1..{CharacterProgress.MaximumQuestId}.");
        }
    }
}
