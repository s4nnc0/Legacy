using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Taverns: the way out of the Central Taverns and the tavern music.</summary>
public static class CityTaverns
{
    public const int TavernGroupScript = 520102;
    public const int TavernMusicReset = 520114;
    public const int CentralTavernPlazaDoor = 0x00060000;

    private sealed record Music(WorldSnapshot World, int Account, int Character);

    private static readonly ConditionalWeakTable<GameSessionContext, Music> TavernMusic = new();

    public static bool IsCentralTavern(int sceneKey) =>
        sceneKey is 0x00030106 or 0x00030206 or 0x00030306;

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 || response.Frames.Count == 0)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode == GameOpcode.GameSync)
            return WithMusic(session, response, world, BinaryPrimitives.ReadInt32BigEndian(request[6..]));
        if (opcode == GameOpcode.SceneInteraction)
            return WithCentralExit(session, request, response, world, repository);
        return response;
    }

    private static GameProtocolResult WithCentralExit(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository)
    {
        var target = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        var sceneKey = session.CurrentSceneKey;
        if (!IsCentralTavern(sceneKey) || session.PendingSceneKey != 0 || response.Frames.Count != 1 ||
            response.Frames[0].Packets.Count != 1 || target != ((sceneKey & 0xFF00) << 16 | CentralTavernPlazaDoor) ||
            !world.TryGetScene(sceneKey, out var tavern) || world.TryGetRoute(tavern.Id, target, out _))
            return response;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || !world.TryGetScene(ForceCity.Resolve("central-plaza", character.Force), out var plaza) ||
            (plaza.Key & 0xFF00) != (sceneKey & 0xFF00) || !CityArrivals.TryGet(plaza.Key, ArrivalDoor.Tavern, out var arrival))
            return response;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = plaza.Key;
        session.PendingSpawn = CityArrivals.SpawnOf(arrival);
        ConsoleLog.Info($"Game[{session.ConnectionId}] {tavern.Id} door 0 (label Central Plaza): to {plaza.Id} at the Tavern door ({arrival.X}, {arrival.Z}).");
        return new([GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(plaza)), response.Frames[0]]);
    }

    private static GameProtocolResult WithMusic(GameSessionContext session, GameProtocolResult response, WorldSnapshot world, int sceneKey)
    {
        var packets = response.Frames[0].Packets;
        if (packets.Count == 0 || BinaryPrimitives.ReadUInt16BigEndian(packets[0]) != (ushort)GameOpcode.GameSync ||
            session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0)
            return response;
        if (packets.Any(packet => RunsScript(packet, TavernGroupScript)))
        {
            TavernMusic.AddOrUpdate(session, new Music(world, session.AccountId, session.CharacterId));
            return response;
        }
        if (!TavernMusic.TryGetValue(session, out var music))
            return response;
        TavernMusic.Remove(session);
        if (!ReferenceEquals(music.World, world) || music.Account != session.AccountId || music.Character != session.CharacterId)
            return response;
        ConsoleLog.Info($"Game[{session.ConnectionId}] tavern music ends in 0x{sceneKey:X8}: 7604 {TavernMusicReset}.");
        return new([response.Frames[0] with { Packets = [packets[0], GameWireCodec.BuildStaticNpcScripts([TavernMusicReset]), .. packets.Skip(1)] },
            .. response.Frames.Skip(1)]);
    }

    /// <summary>7604: u16 opcode, then per script u32 selector, u16 argument length and the arguments.</summary>
    public static bool RunsScript(byte[] packet, int selector)
    {
        if (packet.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.RunStaticNpcScripts)
            return false;
        var offset = 2;
        while (offset + 6 <= packet.Length)
        {
            if (BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(offset)) == selector)
                return true;
            offset += 6 + BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 4));
        }
        return false;
    }
}
