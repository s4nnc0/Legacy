using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// Town population that is held back while <see cref="Enabled"/> is off: the Market customers, the walking townspeople and the officers the
/// scene file stands in the plazas and Markets.
/// </summary>
public static class CityTownAmbience
{
    public const ushort CustomerNameDelta = 741;
    public const int OfficerScriptBase = 2010000000;
    public const int FirstOfficer = 1, LastOfficer = 48;
    public const int MarketOfficerScript = 520121;

    /// <summary>Off: customers, walkers and plaza/Market officers are not shown.</summary>
    public static bool Enabled { get; set; }

    public static bool IsAmbient(int sceneKey, CityNpc npc) =>
        npc.NameDelta == CustomerNameDelta || CityPedestrians.TryGetRoute(sceneKey, npc.EntityId, out _);

    public static IReadOnlyList<CityNpc> Visible(int sceneKey, IReadOnlyList<CityNpc> roster) =>
        Enabled || !roster.Any(npc => IsAmbient(sceneKey, npc)) ? roster : roster.Where(npc => !IsAmbient(sceneKey, npc)).ToArray();

    public static bool IsOfficerScript(int selector) =>
        selector == MarketOfficerScript ||
        selector - OfficerScriptBase is >= FirstOfficer * 10 and < (LastOfficer + 1) * 10;

    /// <summary>Post-processing of an accepted 030A of a plaza or Market.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (Enabled || request.Length != 10 || (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.GameSync ||
            response.Frames.Count == 0 || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;
        var sceneKey = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0 || !world.TryGetScene(sceneKey, out var scene) ||
            scene.Kind != SceneKind.Generic || scene.StaticNpcScripts.Count == 0 ||
            CityArrivals.DoorFor(scene.Id) is not (ArrivalDoor.WestPlaza or ArrivalDoor.CentralPlaza or ArrivalDoor.EastPlaza or ArrivalDoor.Market))
            return response;
        var kept = scene.StaticNpcScripts.Where(selector => !IsOfficerScript(selector)).ToArray();
        if (kept.Length == scene.StaticNpcScripts.Count ||
            repository.GetCharacter(session.AccountId, session.CharacterId) is not { FirstBattleCompleted: true })
            return response;
        var original = GameWireCodec.BuildStaticNpcScripts(scene.StaticNpcScripts);
        var packets = response.Frames[0].Packets.ToList();
        var index = packets.FindIndex(packet => packet.AsSpan().SequenceEqual(original));
        if (index < 0)
            return response;
        if (kept.Length == 0)
            packets.RemoveAt(index);
        else
            packets[index] = GameWireCodec.BuildStaticNpcScripts(kept);
        ConsoleLog.Info($"Game[{session.ConnectionId}] {scene.Id}: {scene.StaticNpcScripts.Count - kept.Length} officer constructors left out.");
        return new([response.Frames[0] with { Packets = packets }, .. response.Frames.Skip(1)]);
    }
}
