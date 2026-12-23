using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The end of an Instructor's Courtyard quest's battle on the Battle side under <see cref="Configuration.ProgressionTestingRule.Retail"/>
/// (<see cref="QuestBattleEnd.Record"/> hands it here).
/// </summary>
internal static class CourtyardQuestBattleEnd
{
    private static readonly ConcurrentDictionary<int, (Guid Attempt, QuestBattleRecord Record)> Pending = new();

    internal static void Record(IGameRepository repository, long connection, BattleAdmission admission, QuestMissionRuntime runtime,
        TutorialAttemptResult result)
    {
        var battle = runtime.Battle;
        var grade = runtime.Evaluation;
        var success = grade != 0;
        var attempt = AttemptOf(repository, admission, battle.Task);
        var honor = QuestResultsHonor.Of(success, runtime.Occupied, runtime.Upgrades, runtime.Knockouts);
        QuestBattleRecord record;
        try
        {
            record = new QuestBattleRecord(CityQuestBattleEnd.KeyOf(battle.Task, Math.Max(attempt, 0)), battle.Task, QuestBattleOutcome.TimeUp, grade,
                TutorialBattleBootstrapCodec.FirstBattleMissionMode, runtime.Knockouts, Byte(runtime.Withdrawals), Byte(runtime.Occupied),
                Byte(runtime.Upgrades), honor, DateTimeOffset.UtcNow)
            {
                Coins = SpoilsReport.CoinsOf(battle.Task),
                SpecialItem = runtime.ItemPick.Special,
                SupportItem = runtime.ItemPick.Support,
                SupportHonor = success && RetailItemEffects.HonorFactor(runtime.ItemPick.Support) ? RetailItemEffects.Honor(honor, runtime.ItemPick.Support) : null,
            };
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: the end's record could not be built ({exception.Message}); nothing saved.");
            return;
        }
        Pending[admission.CharacterId] = (result.AttemptId, record);
        if (!success)
        {
            ConsoleLog.Info($"Battle[{connection}] quest {battle.Task}: the end with no base taken ({record.Knockouts} K.O.s, attempt {attempt}): the quest failed, " +
                "nothing saved (no key, no Honor); the quest stays Accepted for its Continue.");
            return;
        }
        var character = repository.GetCharacter(admission.AccountId, admission.CharacterId);
        if (character is null || QuestProgressStore.Of(repository) is not { } quests || attempt <= 0)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: no character, quest records or active attempt; the end is not saved.");
            return;
        }
        try
        {
            var saved = quests.TryRecordBattle(CharacterProgressIdentity.Of(character), record, record.AwardedHonor);
            var text = $"Battle[{connection}] quest {battle.Task}: the end saved once ({saved.Outcome}): Done grade {record.Evaluation}, Honor +{record.AwardedHonor}, " +
                $"key '{record.Key}', K.O.s {record.Knockouts}, Occupy {record.Occupied}, Upgrades {record.Upgrades}.";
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
