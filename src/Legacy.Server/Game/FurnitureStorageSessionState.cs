namespace Legacy.Server.Game;

public sealed class FurnitureStorageSessionState
{
    private Snapshot? _snapshot;
    private byte[]? _upload;
    private int _uploadOffset;
    private byte? _nextChunkIndex;
    private byte _uploadMode;

    public string PhaseName => _snapshot?.Phase.ToString() ?? "Inactive";

    public void Issue(int characterId, int sceneKey, int target)
    {
        Clear();
        _snapshot = new Snapshot(
            characterId,
            sceneKey,
            target,
            FurnitureStoragePhase.AwaitingSelection,
            FurnitureStorageWireCodec.Context);
    }

    public bool TryAcceptSelection(
        int characterId,
        int sceneKey,
        int context)
    {
        if (_snapshot is not
            {
                Phase: FurnitureStoragePhase.AwaitingSelection
            } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target ||
            context != snapshot.Target)
        {
            Clear();
            return false;
        }

        _snapshot = snapshot with
        {
            Phase = FurnitureStoragePhase.AwaitingData,
            Context = context
        };
        return true;
    }

    public bool TryAcceptData(
        int characterId,
        int sceneKey,
        int context)
    {
        if (_snapshot is not
            {
                Phase: FurnitureStoragePhase.AwaitingData
            } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target ||
            snapshot.Context != context)
        {
            Clear();
            return false;
        }

        _snapshot = snapshot with { Phase = FurnitureStoragePhase.AwaitingBootstrap };
        return true;
    }

    public bool TryAcceptBootstrap(int characterId, int sceneKey)
    {
        if (_snapshot is not { Phase: FurnitureStoragePhase.AwaitingBootstrap } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target)
        {
            Clear();
            return false;
        }
        _snapshot = snapshot with { Phase = FurnitureStoragePhase.Active };
        return true;
    }

    public bool TryBeginUpload(
        int characterId,
        int sceneKey,
        byte mode,
        int serializedLength)
    {
        if (_snapshot is not { Phase: FurnitureStoragePhase.Active } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target ||
            mode != FurnitureStorageWireCodec.HouseTransferMode ||
            !FurnitureStorageWireCodec.IsPossibleSerializedLength(serializedLength))
        {
            Clear();
            return false;
        }

        _upload = new byte[serializedLength];
        _uploadOffset = 0;
        _nextChunkIndex = FurnitureStorageWireCodec.FirstChunkIndex;
        _uploadMode = mode;
        _snapshot = snapshot with { Phase = FurnitureStoragePhase.Uploading };
        return true;
    }

    public bool TryAppendUpload(
        int characterId,
        int sceneKey,
        byte mode,
        byte chunkIndex,
        ReadOnlySpan<byte> data,
        out byte[]? completedUpload)
    {
        completedUpload = null;
        if (_snapshot is not { Phase: FurnitureStoragePhase.Uploading } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target ||
            _upload is null ||
            mode != _uploadMode ||
            data.Length is <= 0 or > FurnitureStorageWireCodec.MaximumChunkLength ||
            data.Length > _upload.Length - _uploadOffset ||
            _nextChunkIndex != chunkIndex)
        {
            Clear();
            return false;
        }

        data.CopyTo(_upload.AsSpan(_uploadOffset));
        _uploadOffset += data.Length;
        _nextChunkIndex = unchecked((byte)(chunkIndex + 1));
        if (_uploadOffset != _upload.Length)
            return true;

        completedUpload = _upload;
        _upload = null;
        _snapshot = snapshot with { Phase = FurnitureStoragePhase.AwaitingCommit };
        return true;
    }

    public bool TryCancel(int characterId, int sceneKey)
    {
        if (_snapshot is not { Phase: FurnitureStoragePhase.Active } snapshot ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != FurnitureStorageWireCodec.Target)
        {
            Clear();
            return false;
        }
        Clear();
        return true;
    }

    public void Clear()
    {
        _snapshot = null;
        _upload = null;
        _uploadOffset = 0;
        _nextChunkIndex = null;
        _uploadMode = 0;
    }

    private sealed record Snapshot(
        int CharacterId,
        int SceneKey,
        int Target,
        FurnitureStoragePhase Phase,
        int Context);

    private enum FurnitureStoragePhase
    {
        AwaitingSelection,
        AwaitingData,
        AwaitingBootstrap,
        Active,
        Uploading,
        AwaitingCommit
    }
}
