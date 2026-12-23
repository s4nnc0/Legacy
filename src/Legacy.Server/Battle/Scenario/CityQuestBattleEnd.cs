using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The end of a city quest's battle on the Battle side under <see cref="Configuration.ProgressionTestingRule.Retail"/>
/// (<see cref="QuestBattleEnd.Record"/> hands it here).
/// </summary>
internal static class CityQuestBattleEnd
{
    private static readonly ConcurrentDictionary<int, (Guid Attempt, QuestBattleRecord Record)> Pending = new();

    /// <summary>The key of a city quest battle's record: the quest and its attempt.</summary>
    internal static string KeyOf(ushort quest, int attempt) => $"{quest}/battle/{attempt}";

    internal static void Record(IGameRepository repository, long connection, BattleAdmission admission, QuestMissionRuntime runtime,
        TutorialAttemptResult result)
    {
        var battle = runtime.Battle;
        var grade = runtime.Evaluation;
        var character = repository.GetCharacter(admission.AccountId, admission.CharacterId);
        var attempt = AttemptOf(repository, admission, battle.Task);
        var honor = QuestResultsHonor.Of(grade != 0, runtime.Occupied, runtime.Upgrades, runtime.Knockouts);
        var record = new QuestBattleRecord(KeyOf(battle.Task, attempt), battle.Task, QuestBattleOutcome.TimeUp, grade,
            TutorialBattleBootstrapCodec.FirstBattleMissionMode, runtime.Knockouts, Byte(runtime.Withdrawals), Byte(runtime.Occupied),
            Byte(runtime.Upgrades), honor, DateTimeOffset.UtcNow)
        {
            Coins = SpoilsReport.CoinsOf(battle.Task),
            SpecialItem = runtime.ItemPick.Special,
            SupportItem = runtime.ItemPick.Support,
            SupportHonor = grade != 0 && RetailItemEffects.HonorFactor(runtime.ItemPick.Support) ? RetailItemEffects.Honor(honor, runtime.ItemPick.Support) : null,
        };
        Pending[admission.CharacterId] = (result.AttemptId, record);
        if (character is null || QuestProgressStore.Of(repository) is not { } quests || attempt <= 0)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: no character, quest records or active attempt; the end is not saved.");
            return;
        }
        var identity = CharacterProgressIdentity.Of(character);
        try
        {
            if (grade == 0)
            {
                var failed = quests.TryMoveActive(identity, battle.Task, attempt, QuestState.Failed, 0);
                // The reason by the battle's rule: below the K.O. goal (quest 1), or its event / time (quest 7).
                var why = runtime.City is { KnockoutGoal: { } goal } ? $"below {goal}" : runtime.CityEndReason;
                var line = $"Battle[{connection}] quest {battle.Task}: the end saved once ({failed.Outcome}): Failed with {record.Knockouts} K.O.s " +
                    $"({why}), attempt {attempt}, no Honor, no record.";
                if (failed.Outcome == QuestChangeOutcome.Applied) ConsoleLog.Info(line); else ConsoleLog.Warning(line);
                return;
            }
            var saved = quests.TryRecordBattle(identity, record, record.AwardedHonor);
            var text = $"Battle[{connection}] quest {battle.Task}: the end saved once ({saved.Outcome}): Done grade {record.Evaluation}, Honor +{record.AwardedHonor}, " +
                $"key '{record.Key}', K.O.s {record.Knockouts}, withdrawals {record.Withdrawals}, Occupy {record.Occupied}.";
            if (saved.Outcome == QuestChangeOutcome.Applied) ConsoleLog.Info(text); else ConsoleLog.Warning(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: the end was not saved ({exception.GetType().Name}); the quest stays Accepted.");
        }
    }

    /// <summary>The record of the battle whose Results this attempt opens, while it waits.</summary>
    internal static bool TryPeek(int characterId, Guid attempt, out QuestBattleRecord record)
    {
        record = null!;
        if (!Pending.TryGetValue(characterId, out var pending) || pending.Attempt != attempt)
            return false;
        record = pending.Record;
        return true;
    }

    /// <summary>The attempt of the character's Accepted / Executing <paramref name="quest"/>; 0 without one.</summary>
    private static int AttemptOf(IGameRepository repository, BattleAdmission admission, ushort quest)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(admission.AccountId, admission.CharacterId)?.ActiveQuests
                .FirstOrDefault(active => active.QuestId == quest && active.State is QuestState.Accepted or QuestState.Executing)?.Attempt ?? 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static byte Byte(int value) => (byte)Math.Clamp(value, 0, byte.MaxValue);
}
