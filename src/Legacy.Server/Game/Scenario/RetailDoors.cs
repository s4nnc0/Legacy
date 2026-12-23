using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The doors of a force's city that the scene file leaves without a route, under testing.progression retail: each leads where its label in
/// LoadData/4003/0001.bin says.
/// </summary>
public static class RetailDoors
{
    /// <summary>The zone byte of the Central Plaza and the East Tavern (low byte of their scene keys).</summary>
    public const byte CentralPlazaZone = 0x03, EastTavernZone = 0x07;

    /// <summary>The 12 doors (4 a city): the zone of the scene, the ordinal of the door and the zone it leads to.</summary>
    private static readonly (byte Zone, ushort Ordinal, string To)[] Doors =
    [
        (CentralPlazaZone, 1, "west-plaza"),
        (CentralPlazaZone, 6, "west-plaza"),
        (CentralPlazaZone, 7, "west-plaza"),
        (EastTavernZone, 1, "guild-room"),
    ];

    private sealed class Warned;

    private static readonly ConditionalWeakTable<GameSessionContext, Warned> Warnings = new();

    /// <summary>The zone a door of a city scene leads to under retail, or null when the scene file routes it (or no such door).</summary>
    public static string? DestinationOf(int sceneKey, int handle)
    {
        var city = (byte)((uint)handle >> 24);
        var zone = (byte)(handle >> 16);
        if (city is < 1 or > 3 || sceneKey != (0x00030000 | city << 8 | zone))
            return null;
        foreach (var door in Doors)
            if (door.Zone == zone && door.Ordinal == (ushort)handle)
                return door.To;
        return null;
    }

    /// <summary>The city byte of a force's own city (its West Plaza's key), or 0 when the scene file has none.</summary>
    public static byte CityOf(WorldSnapshot world, byte force) =>
        world.TryGetScene(ForceCity.Resolve("west-plaza", force), out var plaza) && (plaza.Key & 0x7FFF0000) == 0x00030000 ? (byte)(plaza.Key >> 8) : (byte)0;

    /// <summary>
    /// The answer to an accepted C2S 0A10 under retail: one of the 12 doors, answered by the processor with its bare reply, stages the
    /// destination of its label and gets.
    /// </summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (!ProgressionRules.Retail || request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(request) != (ushort)GameOpcode.SceneInteraction)
            return response;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return response;
        if (ScenarioTen.Active && character.Force is not (5 or 7 or 9) && (session.CurrentSceneKey & 0x7FFF0000) == 0x00030000 &&
            !Warnings.TryGetValue(session, out _))
        {
            Warnings.Add(session, new Warned());
            ConsoleLog.Warning($"Game[{session.ConnectionId}] force {character.Force} is none of scenario 10's forces 5, 7 and 9: its doors lead " +
                $"through the city {CityOf(world, character.Force)} of the scene file.");
        }
        var target = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (session.PendingSceneKey != 0 || !IsBareReply(request, response) || DestinationOf(session.CurrentSceneKey, target) is not { } zone ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || !source.InteractionTargets.Contains(target) ||
            world.TryGetRoute(source.Id, target, out _))
            return response;
        var city = (byte)((uint)target >> 24);
        if (CityOf(world, character.Force) != city || !world.TryGetScene(ForceCity.Resolve(zone, character.Force), out var destination) ||
            destination.Kind != SceneKind.Generic || destination.Key != (0x00030000 | city << 8 | (destination.Key & 0xFF)))
            return response;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = destination.Key;
        session.PendingSpawn = destination.Spawn;
        ConsoleLog.Info($"Game[{session.ConnectionId}] door 0x{target:X8} of {source.Id} (retail): to {destination.Id} by its label.");
        return new GameProtocolResult([GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(destination)), response.Frames[0]]);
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
