using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The Guild Room (0x0003FF19, stage 3000) under testing.progression retail: its 7604 list without the constructor 2010000410.
/// </summary>
public static class RetailGuildRoom
{
    /// <summary>Zhou Tai's constructor in the Guild Room (actor 41, slot 0).</summary>
    public const int GuildRoomActorScript = 2010000410;

    /// <summary>The answer to an accepted GameSync of a Guild Room under retail without <see cref="GuildRoomActorScript"/>.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response, WorldSnapshot world)
    {
        if (!ProgressionRules.Retail || request.Length != 10 || response.Frames.Count == 0 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(request) != (ushort)GameOpcode.GameSync)
            return response;
        var sceneKey = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0 || (sceneKey & 0x7FFF00FF) != 0x00030019 ||
            !world.TryGetScene(sceneKey, out var scene) || !CityGuildRoom.IsGuildRoom(scene.Id) || !scene.StaticNpcScripts.Contains(GuildRoomActorScript))
            return response;
        var original = GameWireCodec.BuildStaticNpcScripts(scene.StaticNpcScripts);
        var packets = response.Frames[0].Packets.ToList();
        var index = packets.FindIndex(packet => packet.AsSpan().SequenceEqual(original));
        if (index < 0)
            return response;
        var kept = scene.StaticNpcScripts.Where(selector => selector != GuildRoomActorScript).ToArray();
        if (kept.Length == 0)
            packets.RemoveAt(index);
        else
            packets[index] = GameWireCodec.BuildStaticNpcScripts(kept);
        ConsoleLog.Info($"Game[{session.ConnectionId}] {scene.Id} (retail): the constructor {GuildRoomActorScript} left out.");
        return new([response.Frames[0] with { Packets = packets }, .. response.Frames.Skip(1)]);
    }
}
