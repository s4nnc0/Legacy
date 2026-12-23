using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public enum FirstBattleResultsPhase : byte
{
    None,
    AwaitingData,
    Displayed,
    HouseTransitionStaged,
    ReturnedToHouse
}

public sealed class FirstBattleResultsState
{
    public FirstBattleResultsPhase Phase { get; private set; }
    public int CharacterId { get; private set; }
    public int SceneKey { get; private set; }
    public int? DataRequestId { get; private set; }
    public int? StatusRequestId { get; private set; }
    public int? ExitRequestId { get; private set; }
    public TutorialAttemptResult? Result { get; private set; }

    public bool TryArm(int characterId, int sceneKey)
        => TryArmCore(characterId, sceneKey, null, FirstBattleResultsPhase.AwaitingData);

    public bool TryArm(int accountId, int characterId, int sceneKey, TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.AccountId == accountId && result.CharacterId == characterId &&
            TryArmCore(characterId, sceneKey, result, FirstBattleResultsPhase.AwaitingData);
    }

    public bool TryAcceptHouseReturn(
        int accountId,
        int characterId,
        int sceneKey,
        TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.AccountId == accountId && result.CharacterId == characterId &&
            TryArmCore(characterId, sceneKey, result, FirstBattleResultsPhase.ReturnedToHouse);
    }

    private bool TryArmCore(
        int characterId,
        int sceneKey,
        TutorialAttemptResult? result,
        FirstBattleResultsPhase phase)
    {
        if (Phase != FirstBattleResultsPhase.None || characterId <= 0 || sceneKey == 0)
            return false;
        CharacterId = characterId;
        SceneKey = sceneKey;
        Result = result;
        Phase = phase;
        return true;
    }

    public bool TryAcceptData(
        int characterId,
        int currentSceneKey,
        int pendingSceneKey,
        int requestId)
    {
        if (!Matches(characterId, currentSceneKey, pendingSceneKey) ||
            Phase != FirstBattleResultsPhase.AwaitingData)
        {
            return false;
        }
        DataRequestId = requestId;
        Phase = FirstBattleResultsPhase.Displayed;
        return true;
    }

    public bool TryAcceptStatus(
        int characterId,
        int currentSceneKey,
        int pendingSceneKey,
        int requestId)
    {
        if (!Matches(characterId, currentSceneKey, pendingSceneKey) ||
            Phase != FirstBattleResultsPhase.Displayed ||
            StatusRequestId.HasValue ||
            DataRequestId == requestId)
        {
            return false;
        }
        StatusRequestId = requestId;
        return true;
    }

    public bool TryAcceptExit(
        int characterId,
        int currentSceneKey,
        int pendingSceneKey,
        int requestId,
        byte selector)
    {
        if (!Matches(characterId, currentSceneKey, pendingSceneKey) ||
            Phase != FirstBattleResultsPhase.Displayed ||
            selector != 0 ||
            DataRequestId == requestId ||
            StatusRequestId == requestId)
        {
            return false;
        }
        ExitRequestId = requestId;
        Phase = FirstBattleResultsPhase.HouseTransitionStaged;
        return true;
    }

    public bool TryRollbackExit(int requestId)
    {
        if (Phase != FirstBattleResultsPhase.HouseTransitionStaged ||
            ExitRequestId != requestId)
        {
            return false;
        }
        ExitRequestId = null;
        Phase = FirstBattleResultsPhase.Displayed;
        return true;
    }

    public void Reset()
    {
        Phase = FirstBattleResultsPhase.None;
        CharacterId = 0;
        SceneKey = 0;
        DataRequestId = null;
        StatusRequestId = null;
        ExitRequestId = null;
        Result = null;
    }

    private bool Matches(int characterId, int currentSceneKey, int pendingSceneKey)
        => CharacterId == characterId &&
           SceneKey == currentSceneKey &&
           pendingSceneKey == 0;
}
