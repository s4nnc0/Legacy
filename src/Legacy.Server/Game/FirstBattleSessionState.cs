namespace Legacy.Server.Game;

public enum FirstBattlePhase
{
    None,
    TaskIssued,
    Offered,
    Accepted,
    DialogueRunning,
    PreparationStaged,
    PreparationActive,
    PreparationDescribed,
    LoadoutDescribed,
    Ready,
    LaunchScheduled,
    Leaving
}

public readonly record struct FirstBattleLaunch(
    int CharacterId,
    int RoomId,
    long Generation);

public sealed class FirstBattleSessionState
{
    private int _nextHandle;
    private CancellationTokenSource? _launchCancellation;
    private long _launchDeadline;
    public CancellationToken LaunchCancellation => _launchCancellation?.Token ?? CancellationToken.None;
    public int RemainingReadyTimer => 1 + (int)Math.Clamp(
        (_launchDeadline - Environment.TickCount64 + 999) / 1000, 0, FirstBattleWireCodec.LaunchDelaySeconds);

    public FirstBattlePhase Phase { get; private set; }
    public int CharacterId { get; private set; }
    public int SourceSceneKey { get; private set; }
    public int Target { get; private set; }
    public int Handle { get; private set; }
    public long Generation { get; private set; }

    public void Issue(int characterId, int sceneKey, int target)
    {
        if (characterId <= 0 || target == 0)
            throw new ArgumentOutOfRangeException(nameof(characterId));
        CancelPendingLaunch();
        CharacterId = characterId;
        SourceSceneKey = sceneKey;
        Target = target;
        Handle = 0;
        Phase = FirstBattlePhase.TaskIssued;
    }

    public bool TryOffer(int characterId, int sceneKey, int target)
    {
        if (!Matches(characterId, sceneKey, target) || Phase != FirstBattlePhase.TaskIssued)
            return false;
        Phase = FirstBattlePhase.Offered;
        return true;
    }

    public bool TryAccept(int characterId, int sceneKey, int target, out int handle)
    {
        handle = 0;
        if (!Matches(characterId, sceneKey, target) || Phase != FirstBattlePhase.Offered)
            return false;
        Handle = checked(++_nextHandle);
        Phase = FirstBattlePhase.Accepted;
        handle = Handle;
        return true;
    }

    public bool TryFinalize(int characterId, int sceneKey, int target, int handle)
    {
        if (!Matches(characterId, sceneKey, target) ||
            Phase != FirstBattlePhase.Accepted || Handle != handle)
        {
            return false;
        }
        Generation = checked(Generation + 1);
        Phase = FirstBattlePhase.DialogueRunning;
        return true;
    }

    public bool TryCompleteDialogue(int characterId, int sceneKey)
    {
        if (CharacterId != characterId || SourceSceneKey != sceneKey ||
            Phase != FirstBattlePhase.DialogueRunning)
        {
            return false;
        }
        Phase = FirstBattlePhase.PreparationStaged;
        return true;
    }

    public bool TryActivatePreparation(int characterId)
    {
        if (CharacterId != characterId || Phase != FirstBattlePhase.PreparationStaged)
            return false;
        Phase = FirstBattlePhase.PreparationActive;
        return true;
    }

    public bool TryDescribePreparation(int characterId)
    {
        if (CharacterId != characterId || Phase != FirstBattlePhase.PreparationActive)
            return false;
        Phase = FirstBattlePhase.PreparationDescribed;
        return true;
    }

    public bool TrySchedule(FirstBattleLaunch launch)
    {
        if (Phase != FirstBattlePhase.Ready ||
            launch.CharacterId != CharacterId || launch.Generation != Generation ||
            launch.RoomId != Handle)
        {
            return false;
        }
        Phase = FirstBattlePhase.LaunchScheduled;
        CancelPendingLaunch();
        _launchCancellation = new CancellationTokenSource();
        _launchDeadline = Environment.TickCount64 + FirstBattleWireCodec.LaunchDelaySeconds * 1000;
        return true;
    }

    public bool MatchesQuestRoom(int characterId, int handle)
        => characterId == CharacterId && handle > 0 && handle == Handle;

    public bool TryQuestLoadout(int characterId, int handle)
    {
        if (!MatchesQuestRoom(characterId, handle) ||
            Phase is not (FirstBattlePhase.PreparationDescribed or FirstBattlePhase.LoadoutDescribed))
            return false;
        Phase = FirstBattlePhase.LoadoutDescribed;
        return true;
    }

    public bool TryQuestReady(int characterId, int handle, out FirstBattleLaunch launch)
    {
        launch = default;
        if (!MatchesQuestRoom(characterId, handle) || Phase != FirstBattlePhase.LoadoutDescribed)
            return false;
        Phase = FirstBattlePhase.Ready;
        launch = new(CharacterId, Handle, Generation);
        return true;
    }

    public bool TryWithdrawQuestReady(int characterId, int handle)
    {
        if (!MatchesQuestRoom(characterId, handle) ||
            Phase is not (FirstBattlePhase.Ready or FirstBattlePhase.LaunchScheduled))
            return false;
        Generation = checked(Generation + 1);
        Phase = FirstBattlePhase.LoadoutDescribed;
        CancelPendingLaunch();
        return true;
    }

    public bool IsLaunchCurrent(FirstBattleLaunch launch)
        => Phase == FirstBattlePhase.LaunchScheduled && launch.Generation == Generation &&
           launch.CharacterId == CharacterId && launch.RoomId == Handle;

    // testing.progression retail: the launch frame (6C01 / 6D01) of the current countdown went out.
    private FirstBattleLaunch? _written;

    public bool LaunchWritten => _written is { } written && IsLaunchCurrent(written);

    public void MarkLaunchWritten(FirstBattleLaunch launch)
    {
        if (IsLaunchCurrent(launch))
            _written = launch;
    }

    public bool TryLeaveQuest(int characterId, int handle)
    {
        if (!MatchesQuestRoom(characterId, handle) ||
            Phase is not (FirstBattlePhase.PreparationDescribed or FirstBattlePhase.LoadoutDescribed or
                FirstBattlePhase.Ready or FirstBattlePhase.LaunchScheduled))
            return false;
        Generation = checked(Generation + 1);
        Phase = FirstBattlePhase.Leaving;
        CancelPendingLaunch();
        return true;
    }

    public void CancelDialogue()
    {
        if (Phase == FirstBattlePhase.DialogueRunning)
            Phase = FirstBattlePhase.TaskIssued;
    }

    public void Reset()
    {
        CancelPendingLaunch();
        Phase = FirstBattlePhase.None;
        CharacterId = 0;
        SourceSceneKey = 0;
        Target = 0;
        Handle = 0;
    }

    private void CancelPendingLaunch()
    {
        _launchCancellation?.Cancel();
        _launchCancellation?.Dispose();
        _launchCancellation = null;
    }

    private bool Matches(int characterId, int sceneKey, int target)
        => CharacterId == characterId && SourceSceneKey == sceneKey && Target == target;
}
