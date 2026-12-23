using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House of a character in the Peach Garden.</summary>
public static class CityPeachGarden
{
    public const string GardenSceneId = "garden";

    private sealed record Visit(WorldSnapshot World, int Account, int Character, int PlazaKey);

    private static readonly ConditionalWeakTable<GameSessionContext, Visit> Visits = new();

    public static readonly IReadOnlyDictionary<int, SceneSpawn> QuartersArrivals = new Dictionary<int, SceneSpawn>
    {
        [0x00031E02] = Arrival(2387, 2536),
        [0x00031E03] = Arrival(2000, 1269),
        [0x00031E04] = Arrival(1590, 2538),
    };

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world)
    {
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.SceneInteraction ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || !world.TryGetScene(session.PendingSceneKey, out var destination))
            return response;

        if (CityPeachNymph.IsPeachGarden(source.Key) && destination.Kind == SceneKind.House)
        {
            Visits.AddOrUpdate(session, new Visit(world, session.AccountId, session.CharacterId, source.Key));
            return response;
        }
        if (source.Kind != SceneKind.House || !Visits.TryGetValue(session, out var visit) || !ReferenceEquals(visit.World, world) ||
            visit.Account != session.AccountId || visit.Character != session.CharacterId || CityPeachNymph.IsPeachGarden(destination.Key) ||
            response.Frames.Count != 2 || response.Frames[0].Packets.Count != 1 ||
            BinaryPrimitives.ReadUInt16BigEndian(response.Frames[0].Packets[0]) != (ushort)GameOpcode.SceneTransition)
            return response;

        if (destination.Id == GardenSceneId)
        {
            session.PendingSceneKey = 0;
            session.PendingSpawn = null;
            ConsoleLog.Info($"Game[{session.ConnectionId}] House in the Peach Garden: the Garden cannot be entered.");
            return new([.. response.Frames.Skip(1)]);
        }
        if (!world.TryGetScene(visit.PlazaKey, out var plaza) || !QuartersArrivals.TryGetValue(plaza.Key, out var arrival))
            return response;
        Visits.Remove(session);
        session.PendingSceneKey = plaza.Key;
        session.PendingSpawn = arrival;
        ConsoleLog.Info($"Game[{session.ConnectionId}] House exit in the Peach Garden: back to {plaza.Id} ({arrival.X}, {arrival.Z}).");
        return new([response.Frames[0] with { Packets = [GameWireCodec.BuildSceneTransition(plaza)] }, .. response.Frames.Skip(1)]);
    }

    /// <summary>
    /// A House entered from the Peach Garden plaza <paramref name="plazaKey"/> by a request other than 0A10 (the Quarters door's menu).
    /// </summary>
    internal static void Entered(GameSessionContext session, WorldSnapshot world, int plazaKey) =>
        Visits.AddOrUpdate(session, new Visit(world, session.AccountId, session.CharacterId, plazaKey));

    private static SceneSpawn Arrival(short x, short z) =>
        new(x, z, CityNpcRoster.GroundSnapHeight, CityNpcRoster.HeadingToward(x, z, 2000, 1990));
}
