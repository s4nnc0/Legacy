using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// C2S 0A10 that no route, retargeter or hook answered with a scene change, and its answer under testing.progression retail.
/// </summary>
public static class SceneDoorFallback
{
    /// <summary>
    /// The answer of an unanswered door: [680B of the current scene] [the processor's 0A10 reply]; the response itself otherwise.
    /// </summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, Func<Scene, byte[]> transitionOf)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(transitionOf);
        if (!ProgressionRules.Retail || request.Length != 10 ||
            BinaryPrimitives.ReadUInt16BigEndian(request) != (ushort)GameOpcode.SceneInteraction ||
            session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0 ||
            !IsBareReply(request, response) || !world.TryGetScene(session.CurrentSceneKey, out var scene) ||
            scene.Kind is not (SceneKind.Generic or SceneKind.House or SceneKind.Type4))
            return response;
        var target = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        var spawn = session.Spawn;
        var transition = transitionOf(scene);
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = scene.Key;
        session.PendingSpawn = spawn;
        ConsoleLog.Info($"Game[{session.ConnectionId}] door 0x{target:X8} of {scene.Id} leads nowhere (retail): 680B of the same scene " +
            $"at ({spawn.X}, {spawn.Z}), the client's door field cleared by the scene's init.");
        return new GameProtocolResult([GameOutboundFrame.One(transition), response.Frames[0]]);
    }

    /// <summary>The processor's answer to a door without a route: one immediate frame with exactly 0A10 {seq, 0, handle, −1}.</summary>
    private static bool IsBareReply(ReadOnlySpan<byte> request, GameProtocolResult response)
    {
        if (response.Frames.Count != 1)
            return false;
        var frame = response.Frames[0];
        if (frame.Packets.Count != 1 || frame.Delay != TimeSpan.Zero || frame.CanSend is not null || frame.Cancellation.CanBeCanceled)
            return false;
        return frame.Packets[0].AsSpan().SequenceEqual(GameWireCodec.BuildSceneInteractionCompletion(
            BinaryPrimitives.ReadInt32BigEndian(request[2..]), BinaryPrimitives.ReadInt32BigEndian(request[6..])));
    }
}
