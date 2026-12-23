using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class DojoHouseExit
{
    /// <summary>The House's front exit as C2S 0A10 names it (scene-routes.json "House front exit").</summary>
    public const int ExitHandle = 0x02000000;

    /// <summary>The answer with this type's rule; every other answer is the object it is.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(repository);
        if (!ProgressionRules.Retail)
            return response;
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(request) != (ushort)GameOpcode.SceneInteraction ||
            BinaryPrimitives.ReadInt32BigEndian(request[6..]) != ExitHandle ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var house) || house.Kind != SceneKind.House ||
            !FirstBattleReport.IsPlaza(session.PendingSceneKey) || !world.TryGetScene(session.PendingSceneKey, out var plaza) ||
            plaza.Kind != SceneKind.Generic || !Accepted(request, response, plaza))
            return response;

        CharacterProgress? progress;
        try
        {
            progress = CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House exit (retail): the Dojo enrolment could not be read " +
                $"({exception.GetType().Name}); the Exit leads to {plaza.Id} unchanged.");
            return response;
        }
        if (progress is not { DojoEnrolled: true })
            return response;
        // S as A: the move to the Courtyard enrolls both grades, so the Exit leads both there.
        if (repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character ||
            !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out var arrival))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House exit (retail): enrolled in the Dojo, but no Courtyard for the character; " +
                $"the Exit leads to {plaza.Id} unchanged.");
            return response;
        }
        session.PendingSceneKey = courtyard.Key;
        session.PendingSpawn = arrival;
        ConsoleLog.Info($"Game[{session.ConnectionId}] House exit (retail): enrolled in the Dojo, the Exit leads to the Courtyard " +
            $"0x{courtyard.Key:X8} at ({arrival.X}, {arrival.Z}, height {arrival.Height}) instead of {plaza.Id}.");
        return new GameProtocolResult([GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(courtyard)), response.Frames[1]]);
    }

    /// <summary>
    /// The processor's answer to an accepted door: [680B of <paramref name="plaza"/>] [0A10 {seq, 0, handle, −1}], one packet each.
    /// </summary>
    private static bool Accepted(ReadOnlySpan<byte> request, GameProtocolResult response, Scene plaza)
    {
        if (response.Frames.Count != 2 || response.Frames[0].Packets.Count != 1 || response.Frames[1].Packets.Count != 1 ||
            !response.Frames[0].Packets[0].AsSpan().SequenceEqual(GameWireCodec.BuildSceneTransition(plaza)))
            return false;
        var reply = response.Frames[1].Packets[0];
        return reply.AsSpan().SequenceEqual(GameWireCodec.BuildSceneInteractionCompletion(
            BinaryPrimitives.ReadInt32BigEndian(request[2..]), BinaryPrimitives.ReadInt32BigEndian(request[6..])));
    }
}
