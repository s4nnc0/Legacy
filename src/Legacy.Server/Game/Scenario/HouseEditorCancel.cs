using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The Cancel of the House editor (C2S 09 1D, Storage ▸ Arrange) and of the Garden Shed (C2S 09 2E) that the editor's state does not
/// accept, under testing.progression retail.
/// </summary>
public static class HouseEditorCancel
{
    /// <summary>Whether an unaccepted 09 1D in <paramref name="scene"/> is answered with the House's 680B.</summary>
    public static bool Releases(GameSessionContext session, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scene);
        if (!ProgressionRules.Retail || session.PendingSceneKey != 0 || scene.Kind != SceneKind.House || session.CurrentSceneKey != scene.Key)
            return false;
        ConsoleLog.Info($"Game[{session.ConnectionId}] House editor Cancel not accepted (retail): 680B of the House 0x{scene.Key:X8} all the same.");
        return true;
    }

    /// <summary>Whether an unaccepted 09 2E in <paramref name="scene"/> is answered with the Garden's 680B.</summary>
    public static bool ReleasesShed(GameSessionContext session, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scene);
        if (!ProgressionRules.Retail || session.PendingSceneKey != 0 || scene.Kind != SceneKind.Type4 || session.CurrentSceneKey != scene.Key ||
            !string.Equals(scene.Id, GardenShedWireCodec.SceneId, StringComparison.Ordinal))
            return false;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Garden Shed Cancel not accepted (retail): 680B of the Garden 0x{scene.Key:X8} all the same.");
        return true;
    }
}
