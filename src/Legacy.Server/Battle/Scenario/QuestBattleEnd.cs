using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The end of a quest battle on the Battle side.</summary>
internal static class QuestBattleEnd
{
    private static readonly ConcurrentDictionary<int, (Guid Attempt, QuestBattleRecord Record)> Pending = new();

    internal static void Record(IGameRepository repository, long connection, BattleAdmission admission, QuestMissionRuntime runtime,
        TutorialAttemptResult result)
    {
        // testing.progression retail: a city quest's end, its key by attempt and its failure (CityQuestBattleEnd.cs).
        if (Configuration.ProgressionRules.Retail && runtime.IsCity)
        {
            Pending.TryRemove(admission.CharacterId, out _);
            CityQuestBattleEnd.Record(repository, connection, admission, runtime, result);
            return;
        }
        // testing.progression retail: an Instructor's Courtyard quest's end, its key by attempt, a failure writes nothing
        // (CourtyardQuestBattleEnd.cs).
        if (Configuration.ProgressionRules.Retail && runtime.IsCourtyard)
        {
            Pending.TryRemove(admission.CharacterId, out _);
            CourtyardQuestBattleEnd.Record(repository, connection, admission, runtime, result);
            return;
        }
        var battle = runtime.Battle;
        var record = new QuestBattleRecord(QuestBattleRecord.KeyOf(battle.Task), battle.Task,
            runtime.Ending == QuestEnding.TimeUp ? QuestBattleOutcome.TimeUp : QuestBattleOutcome.Goal, runtime.Evaluation,
            TutorialBattleBootstrapCodec.FirstBattleMissionMode, runtime.Knockouts, Byte(runtime.Withdrawals), Byte(runtime.Occupied),
            Byte(runtime.Upgrades), battle.Honor, DateTimeOffset.UtcNow)
        {
            // The spoils are chosen once, at the end, and kept with the record: a reconnect's report shows the same.
            Coins = Game.Scenario.SpoilsReport.CoinsOf(battle.Task),
            // The room's items frozen with the record: the report's support slot 0 and the Honor the client computes from it
            // (Battle/RetailItemEffects.cs), the same after a reconnect.
            SpecialItem = runtime.ItemPick.Special,
            SupportItem = runtime.ItemPick.Support,
            SupportHonor = RetailItemEffects.HonorFactor(runtime.ItemPick.Support) ? RetailItemEffects.Honor(battle.Honor, runtime.ItemPick.Support) : null,
        };
        var character = repository.GetCharacter(admission.AccountId, admission.CharacterId);
        // 546: the spoils of the boxes and the pouch taken (Game/Scenario/ItemsReport.cs), chosen once with the record.
        if (runtime.IsItems)
            record = Game.Scenario.ItemsReport.SpoilsOf(record, runtime.ItemsWeaponTaken, runtime.ItemsGearTaken, runtime.ItemsPouchTaken, character?.Gender ?? 0);
        Pending[admission.CharacterId] = (result.AttemptId, record);
        if (character is null || QuestProgressStore.Of(repository) is not { } quests)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: no character or quest records; the end is not saved.");
            return;
        }
        // 546 is no active quest: its end moves its own way None → Won in the one save (Domain/ItemsLessonState.cs).
        if (runtime.IsItems)
        {
            RecordItems(quests, connection, character, record);
            return;
        }
        try
        {
            // The Honor with the support item's factor, once with the record's key (Battle/RetailItemEffects.cs).
            var saved = quests.TryRecordBattle(CharacterProgressIdentity.Of(character), record, record.AwardedHonor);
            var text = $"Battle[{connection}] quest {battle.Task}: the end saved once ({saved.Outcome}): Done grade {record.Evaluation}, Honor +{record.AwardedHonor}" +
                (record.SupportHonor is null ? "" : $" (base {battle.Honor}, support item {record.SupportItem})") + ", " +
                $"K.O.s {record.Knockouts}, withdrawals {record.Withdrawals}.";
            if (saved.Outcome == QuestChangeOutcome.Applied) ConsoleLog.Info(text); else ConsoleLog.Warning(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest {battle.Task}: the end was not saved ({exception.GetType().Name}); the quest stays Accepted.");
        }
    }

    /// <summary>
    /// 546's one save (<see cref="IQuestProgressRepository.TryRecordItemsBattle"/>): Won, Honor + the battle's, the record with its spoils.
    /// </summary>
    private static void RecordItems(IQuestProgressRepository quests, long connection, Character character, QuestBattleRecord record)
    {
        try
        {
            var saved = quests.TryRecordItemsBattle(CharacterProgressIdentity.Of(character), record, record.AwardedHonor);
            var text = $"Battle[{connection}] quest 546: the end saved once ({saved.Outcome}): Won, grade {record.Evaluation}, Honor +{record.AwardedHonor}, " +
                $"the spoils {record.Weapons.Count} weapon(s), {record.Gear.Count} gear piece(s), {record.Spoils.Count} item(s), {record.Coins.Count} coin(s); " +
                $"K.O.s {record.Knockouts}, withdrawals {record.Withdrawals}.";
            if (saved.Outcome == QuestChangeOutcome.Applied) ConsoleLog.Info(text); else ConsoleLog.Warning(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Battle[{connection}] quest 546: the end was not saved ({exception.GetType().Name}); 546 stays as it was.");
        }
    }

    /// <summary>The record of the battle whose Results this attempt opens, while it waits (it stays until a newer battle's).</summary>
    internal static bool TryPeek(int characterId, Guid attempt, out QuestBattleRecord record)
    {
        // testing.progression retail: a city quest's record (CityQuestBattleEnd.cs).
        if (Configuration.ProgressionRules.Retail && CityQuestBattleEnd.TryPeek(characterId, attempt, out record)) return true;
        // testing.progression retail: an Instructor's Courtyard quest's record (CourtyardQuestBattleEnd.cs).
        if (Configuration.ProgressionRules.Retail && CourtyardQuestBattleEnd.TryPeek(characterId, attempt, out record)) return true;
        record = null!;
        if (!Pending.TryGetValue(characterId, out var pending) || pending.Attempt != attempt)
            return false;
        record = pending.Record;
        return true;
    }

    private static byte Byte(int value) => (byte)Math.Clamp(value, 0, byte.MaxValue);
}
