using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The Honor of the First Battle itself (task 573, mode 9) under <see cref="Configuration.ProgressionTestingRule.Retail"/>, in one place.
/// </summary>
public static class FirstBattleHonor
{
    /// <summary>The First Battle's own Honor (9:25: at least 1 for a battle other than Training).</summary>
    public const byte BattleHonor = 1;

    /// <summary>The QUEST Results row's Honor, +55 of the row.</summary>
    public const int ResultsHonorOffset = 55;

    /// <summary>The QUEST Results row's place, +56 of the row.</summary>
    public const int ResultsPlaceOffset = 56;

    /// <summary>The place "(1st)", text 18:278.</summary>
    public const byte FirstPlace = 0;

    /// <summary>The quest of the First Battle.</summary>
    public const ushort QuestId = 573;

    /// <summary>The reward key of the First Battle: one for the character, whatever attempt ends first.</summary>
    public static string RewardKey(TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return CharacterRewardKey;
    }

    /// <summary>The key <see cref="RewardKey"/> gives: the quest and the battle, without an attempt.</summary>
    public const string CharacterRewardKey = "573/first-battle";

    /// <summary>The Honor of the Results row: <see cref="BattleHonor"/> for a won attempt (every end under retail is one).</summary>
    public static byte ResultsHonor(TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome == TutorialAttemptOutcome.Victory ? BattleHonor : (byte)0;
    }

    /// <summary>Writes the Results row's Honor and place into the 13:02 record whose row starts at <paramref name="row"/>.</summary>
    public static void WriteResultsRow(byte[] blob, int row, TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(blob);
        blob[row + ResultsHonorOffset] = ResultsHonor(result);
        blob[row + ResultsPlaceOffset] = FirstPlace;
    }

    /// <summary>Gives the battle's Honor and records the grade of <paramref name="result"/> once for its attempt.</summary>
    public static RewardResult? Apply(IGameRepository repository, long connectionId, TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(result);
        if (CharacterProgressStore.Of(repository) is not { } store)
        {
            ConsoleLog.Warning($"Battle[{connectionId}] First Battle (retail): the storage keeps no progress records; Honor not given.");
            return null;
        }
        RewardResult given;
        try
        {
            var character = repository.GetCharacter(result.AccountId, result.CharacterId);
            if (character is null)
            {
                ConsoleLog.Warning($"Battle[{connectionId}] First Battle (retail): character {result.CharacterId} is gone; Honor not given.");
                return null;
            }
            given = store.TryApplyReward(CharacterProgressIdentity.Of(character), RewardKey(result), new RewardGrant
            {
                HonorDelta = BattleHonor,
                FirstBattleEvaluation = checked((byte)result.Evaluation),
                // The House report (035A row 0, wire 39) shows the K.O.s of the Results row again; the Instructor after the battle and the
                // House report wait for this stage.
                FirstBattleKnockouts = result.KnockoutCount,
                Stage = ScenarioStage.Report573,
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Battle[{connectionId}] First Battle (retail): Honor of character {result.CharacterId} not saved " +
                $"({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}); the battle ends without it.");
            return null;
        }
        ConsoleLog.Info($"Battle[{connectionId}] First Battle (retail): grade {result.Evaluation}, {result.KnockoutCount} K.O.s, " +
            (given.Outcome == RewardOutcome.Applied ? $"Honor +{BattleHonor}" : "no Honor again") +
            $" for character {result.CharacterId} ({given.Outcome}; Honor now {given.Progress?.Honor.ToString() ?? "unknown"}).");
        return given;
    }
}
