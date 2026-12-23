namespace Legacy.Server.Game;

public sealed class ArmorySessionState
{
    private Snapshot? _snapshot;

    public void Set(
        int characterId,
        int sceneKey,
        int target,
        byte interactionMode,
        IReadOnlyDictionary<byte, int> weaponInstanceIdsByToken)
    {
        ArgumentNullException.ThrowIfNull(weaponInstanceIdsByToken);
        _snapshot = new Snapshot(
            characterId,
            sceneKey,
            target,
            interactionMode,
            weaponInstanceIdsByToken.ToDictionary());
    }

    public bool TryConsume(
        int characterId,
        int sceneKey,
        int target,
        byte interactionMode,
        byte token,
        out int weaponInstanceId)
    {
        weaponInstanceId = 0;
        var snapshot = _snapshot;
        _snapshot = null;
        return snapshot is not null &&
               snapshot.CharacterId == characterId &&
               snapshot.SceneKey == sceneKey &&
               snapshot.Target == target &&
               snapshot.InteractionMode == interactionMode &&
               snapshot.WeaponInstanceIdsByToken.TryGetValue(token, out weaponInstanceId);
    }

    public void Clear() => _snapshot = null;

    private sealed record Snapshot(
        int CharacterId,
        int SceneKey,
        int Target,
        byte InteractionMode,
        Dictionary<byte, int> WeaponInstanceIdsByToken);
}
