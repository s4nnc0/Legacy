namespace Legacy.Server.Game;

/// <summary>One authenticated Garden Shed entry.</summary>
public sealed class GardenShedSessionState
{
    private Snapshot? _snapshot;

    public string PhaseName => _snapshot?.Phase.ToString() ?? "Inactive";

    public void Issue(int characterId, int sceneKey, int target)
    {
        Clear();
        _snapshot = new Snapshot(characterId, sceneKey, target, Phase.AwaitingOpen);
    }

    public bool TryAcceptOpen(
        int characterId,
        int sceneKey,
        int context,
        ushort taskId,
        byte interactionMode)
    {
        if (!Matches(characterId, sceneKey, context) ||
            _snapshot!.Phase != Phase.AwaitingOpen ||
            taskId != GardenShedWireCodec.TaskId ||
            interactionMode != GardenShedWireCodec.InteractionMode)
        {
            Clear();
            return false;
        }

        _snapshot = _snapshot with { Phase = Phase.AwaitingInitialize };
        return true;
    }

    public bool TryAcceptInitialize(
        int characterId,
        int sceneKey,
        int context,
        ushort taskId,
        byte interactionMode,
        out bool enterManagement)
    {
        enterManagement = false;
        if (!Matches(characterId, sceneKey, context) ||
            _snapshot!.Phase is not (Phase.AwaitingInitialize or Phase.Active) ||
            taskId != GardenShedWireCodec.TaskId ||
            interactionMode != GardenShedWireCodec.InteractionMode)
        {
            Clear();
            return false;
        }

        enterManagement = _snapshot.Phase == Phase.AwaitingInitialize;
        _snapshot = _snapshot with { Phase = Phase.Active };
        return true;
    }

    public bool TryCancel(int characterId, int sceneKey, ushort taskId, byte interactionMode)
    {
        var accepted = Matches(characterId, sceneKey, GardenShedWireCodec.Target) &&
            _snapshot!.Phase == Phase.Active &&
            taskId == GardenShedWireCodec.TaskId &&
            interactionMode == GardenShedWireCodec.InteractionMode;
        if (accepted)
            Clear();
        return accepted;
    }

    public void Clear() => _snapshot = null;

    private bool Matches(int characterId, int sceneKey, int context)
        => MatchesScene(characterId, sceneKey) &&
           _snapshot!.Target == GardenShedWireCodec.Target &&
           context == _snapshot.Target;

    private bool MatchesScene(int characterId, int sceneKey)
        => _snapshot is { } snapshot &&
           snapshot.CharacterId == characterId &&
           snapshot.SceneKey == sceneKey;

    private sealed record Snapshot(int CharacterId, int SceneKey, int Target, Phase Phase);

    private enum Phase
    {
        AwaitingOpen,
        AwaitingInitialize,
        Active
    }
}
