namespace Legacy.Server.Game;

public sealed class WardrobeSessionState
{
    private Snapshot? _snapshot;

    public void Set(
        int characterId,
        int sceneKey,
        int target,
        byte gender,
        IReadOnlyList<ushort[]> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count != ClientGearCatalog.GroupCount)
            throw new ArgumentException("A wardrobe roster requires five groups.", nameof(groups));
        _snapshot = new Snapshot(
            characterId,
            sceneKey,
            target,
            gender,
            groups.Select(static group => group.ToArray()).ToArray());
    }

    public bool TryResolve(
        int characterId,
        int sceneKey,
        int target,
        ReadOnlySpan<byte> selections,
        out byte gender,
        out ushort[] equipmentIds)
    {
        gender = 0;
        equipmentIds = new ushort[ClientGearCatalog.GroupCount];
        if (_snapshot is not { } snapshot ||
            selections.Length != ClientGearCatalog.GroupCount ||
            snapshot.CharacterId != characterId ||
            snapshot.SceneKey != sceneKey ||
            snapshot.Target != target)
        {
            return false;
        }

        for (var group = 0; group < equipmentIds.Length; group++)
        {
            var selection = selections[group];
            if (selection == 0)
                continue;
            if (selection > snapshot.Groups[group].Length)
                return false;
            equipmentIds[group] = snapshot.Groups[group][selection - 1];
        }
        gender = snapshot.Gender;
        return true;
    }

    public void Clear() => _snapshot = null;

    private sealed record Snapshot(
        int CharacterId,
        int SceneKey,
        int Target,
        byte Gender,
        ushort[][] Groups);
}
