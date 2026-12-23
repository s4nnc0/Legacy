using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House exit leads back to the plaza whose Quarters door the player took.</summary>
public static class CityHouseReturn
{
    private sealed record Entry(WorldSnapshot World, int Account, int Character, int PlazaKey);

    private static readonly ConditionalWeakTable<GameSessionContext, Entry> Entries = new();

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.SceneInteraction ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || !world.TryGetScene(session.PendingSceneKey, out var destination))
            return response;

        if (destination.Kind == SceneKind.House && IsPlaza(source))
        {
            Entries.AddOrUpdate(session, new Entry(world, session.AccountId, session.CharacterId, source.Key));
            return response;
        }
        if ((source.Kind != SceneKind.House && source.Id != "garden") ||
            CityArrivals.DoorFor(destination.Id) != ArrivalDoor.WestPlaza || !Entries.TryGetValue(session, out var entry))
            return response;
        if (!ReferenceEquals(entry.World, world) || entry.Account != session.AccountId || entry.Character != session.CharacterId ||
            entry.PlazaKey == destination.Key || (entry.PlazaKey & 0xFF00) != (destination.Key & 0xFF00) ||
            !world.TryGetScene(entry.PlazaKey, out var plaza) || !CityArrivals.TryGet(plaza.Key, ArrivalDoor.Quarters, out var arrival) ||
            repository.GetCharacter(session.AccountId, session.CharacterId) is not { FirstBattleCompleted: true } ||
            response.Frames.Count != 2 || response.Frames[0].Packets.Count != 1 || response.Frames[1].Packets.Count != 1 ||
            !response.Frames[0].Packets[0].AsSpan().SequenceEqual(GameWireCodec.BuildSceneTransition(destination)))
            return response;
        Entries.Remove(session);
        session.PendingSceneKey = plaza.Key;
        session.PendingSpawn = CityArrivals.SpawnOf(arrival);
        ConsoleLog.Info($"Game[{session.ConnectionId}] {source.Id} exit: back to {plaza.Id} at the Quarters door ({arrival.X}, {arrival.Z}).");
        return new([response.Frames[0] with { Packets = [GameWireCodec.BuildSceneTransition(plaza)] }, .. response.Frames.Skip(1)]);
    }

    /// <summary>
    /// A House entered from <paramref name="plazaKey"/> by a request other than 0A10 (the Quarters door's menu): its exit leads back there.
    /// </summary>
    internal static void Entered(GameSessionContext session, WorldSnapshot world, int plazaKey) =>
        Entries.AddOrUpdate(session, new Entry(world, session.AccountId, session.CharacterId, plazaKey));

    private static bool IsPlaza(Scene scene) =>
        CityArrivals.DoorFor(scene.Id) is ArrivalDoor.WestPlaza or ArrivalDoor.CentralPlaza or ArrivalDoor.EastPlaza;
}
