using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Arrivals of the Guild Room (0x00030119/0219/0319).</summary>
public static class CityGuildRoom
{
    public const short DoorX = 200, ArrivalZ = 325, InsideZ = 185;

    public static bool IsGuildRoom(string sceneId) => sceneId.EndsWith("guild-room", StringComparison.Ordinal);

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world)
    {
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.SceneInteraction ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || !world.TryGetScene(session.PendingSceneKey, out var destination))
            return response;
        if (IsGuildRoom(destination.Id))
        {
            session.PendingSpawn = new SceneSpawn(DoorX, ArrivalZ, CityNpcRoster.GroundSnapHeight,
                CityNpcRoster.HeadingToward(DoorX, ArrivalZ, DoorX, InsideZ));
            ConsoleLog.Info($"Game[{session.ConnectionId}] {destination.Id}: in front of the door ({DoorX}, {ArrivalZ}).");
            return response;
        }
        if (IsGuildRoom(source.Id) && CityCourtyard.TryGetCity(destination.Key, out var city) && destination.Key == city.CourtyardKey &&
            city.Offices.FirstOrDefault(office => office.Owner is null) is { } office)
        {
            session.PendingSpawn = CityCourtyard.DoorReturn(office);
            ConsoleLog.Info($"Game[{session.ConnectionId}] {source.Id} to {destination.Id}: in front of office door {office.Door}.");
        }
        return response;
    }
}
