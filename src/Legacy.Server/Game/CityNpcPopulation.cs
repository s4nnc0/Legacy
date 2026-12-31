using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// Server-owned class-01 town NPCs: 030A announcement and minimap markers, 030F/0310/0330 hydration, 0A0F clicks and 1114 hand-over between
/// town guide scripts.
/// </summary>
public static class CityNpcPopulation
{
    private const int MarkerLimit = 64;
    private const int AnnouncementLimit = 0x834;
    private const int TargetLimit = 32;

    private sealed record Conversation(WorldSnapshot World, int Account, int Character, int Scene, int EntityId, int Selector);

    private static readonly ConditionalWeakTable<GameSessionContext, Conversation> Conversations = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length == 13 && session.AccountId > 0 && session.CharacterId > 0)
            return CityNpcMenus.TryAnswer(session, packet, world, out result);
        if (packet.Length == 10 && session.AccountId > 0 && session.CharacterId > 0 &&
            CityNpcMenus.IsHouseRequest(BinaryPrimitives.ReadUInt16BigEndian(packet)))
            return CityNpcMenus.TryAnswerHouse(session, packet, world, out result);
        if (packet.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.EntityInfo or GameOpcode.EntityPosition or GameOpcode.EntityAppearance or
            GameOpcode.EntityAppearanceVariant11 or GameOpcode.NpcInteraction))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var entity = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        if (!world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.Generic ||
            !CityNpcRoster.TryFind(session, scene.Key, entity, out var npc))
            return false;

        result = opcode switch
        {
            GameOpcode.EntityInfo => GameProtocolResult.One(CityNpcWireCodec.BuildIdentity(
                sequence, npc.EntityId, SceneForce(scene.Key), 0, npc.NameDelta, npc.RoleCode)),
            GameOpcode.EntityPosition => Position(session, world, scene.Key, sequence, npc),
            GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11 => GameProtocolResult.One(
                CityNpcWireCodec.BuildAppearance(opcode, sequence, npc.EntityId, npc.ModelId)),
            _ => Click(session, sequence, npc, world, scene.Key),
        };
        return true;
    }

    private static GameProtocolResult Position(GameSessionContext session, WorldSnapshot world, int sceneKey, int sequence, CityNpc npc)
    {
        if (!CityPedestrians.TryGetRoute(sceneKey, npc.EntityId, out var route))
            return GameProtocolResult.One(CityNpcWireCodec.BuildPosition(
                sequence, npc.EntityId, new SceneSpawn(npc.X, npc.Z, CityNpcRoster.GroundSnapHeight, npc.Heading)));
        var now = CityPedestrians.Now;
        var reply = GameOutboundFrame.One(CityNpcWireCodec.BuildPosition(sequence, npc.EntityId, CityPedestrians.PositionAt(route, now)));
        return new([reply, .. CityPedestrians.Hydrated(session, world, sceneKey, now)]);
    }

    public static bool IsTalkingTo(GameSessionContext session, int entityId) =>
        Conversations.TryGetValue(session, out var conversation) && conversation.EntityId == entityId;

    private static GameProtocolResult Click(GameSessionContext session, int sequence, CityNpc npc,
        WorldSnapshot world, int sceneKey)
    {
        CityNpcMenus.Forget(session);
        var turn = TurnToward(session, sceneKey, npc);
        if (npc.Click == CityNpcClick.Menu && CityNpcMenus.LayoutFor(npc.MenuKey) is { } layout &&
            session.OutstandingClientScript is null && session.PendingFarewellRemoval == 0)
        {
            var menu = WithTurn(CityNpcMenus.Open(session, world, sceneKey, sequence, npc, layout), turn);
            // Clerk, Marshal and Sergeant only; one private notice per successful menu click.
            if ((npc.MenuKey is CityNpcRoster.ClerkRole or 7 or 238) &&
                Runtime.OnlinePopulation.NoticeFor(session) is { } notice)
                return new GameProtocolResult([.. menu.Frames, GameOutboundFrame.One(notice)]);
            return menu;
        }
        var completion = GameWireCodec.BuildNpcInteractionCompletion(sequence, npc.EntityId);
        if (npc.Click == CityNpcClick.Script && session.OutstandingClientScript is null &&
            !session.ClickMenuOpen && session.PendingFarewellRemoval == 0)
        {
            session.OutstandingClientScript = npc.Selector;
            Conversations.AddOrUpdate(session, new Conversation(world, session.AccountId, session.CharacterId,
                sceneKey, npc.EntityId, npc.Selector));
            ConsoleLog.Info($"Game[{session.ConnectionId}] town NPC {npc.Label} 0x{npc.EntityId:X8}: script {npc.Selector}.");
            return WithTurn(GameProtocolResult.Aggregate(completion, BuildScriptStart(npc.Selector, npc.EntityId)), turn);
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] town NPC {npc.Label} 0x{npc.EntityId:X8}: completion without task.");
        return WithTurn(GameProtocolResult.One(completion), turn);
    }

    /// <summary>680E on the NPC's own spot with prediction 0.</summary>
    public static byte[]? TurnToward(GameSessionContext session, int sceneKey, CityNpc npc)
    {
        if (CityPedestrians.TryGetRoute(sceneKey, npc.EntityId, out _)) return null;
        var player = session.LastPosition;
        if ((player.X == npc.X && player.Z == npc.Z) || (player.X == 0 && player.Z == 0)) return null;
        return CityPedestrians.BuildReport(npc.EntityId, npc.X, npc.Z,
            CityNpcRoster.HeadingToward(npc.X, npc.Z, player.X, player.Z), 0);
    }

    private static GameProtocolResult WithTurn(GameProtocolResult result, byte[]? turn) =>
        turn is null ? result : new([result.Frames[0] with { Packets = [.. result.Frames[0].Packets, turn] }, .. result.Frames.Skip(1)]);

    /// <summary>Adds the scene roster to the 030A reply of a town scene sync.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world)
    {
        if (request.Length >= 2 && (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) == GameOpcode.ClientScriptCompletion)
            return Continue(session, request, response, world);
        if (request.Length >= 2 && (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) is
            GameOpcode.MovementFull or GameOpcode.MovementShort or GameOpcode.Heartbeat)
        {
            var walk = CityPedestrians.Continue(session, CityPedestrians.Now);
            return walk.Count == 0 ? response : new([.. response.Frames, .. walk]);
        }
        if (request.Length == 10 && (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) == GameOpcode.GameSync)
            CityPedestrians.Resynchronized(session, BinaryPrimitives.ReadInt32BigEndian(request[6..]));
        if (request.Length != 10 || (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.GameSync ||
            response.Frames.Count == 0 || response.Frames[0].Packets.Count == 0)
            return response;
        var sceneKey = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        var roster = CityNpcRoster.ForSession(session, sceneKey);
        // The players already in the scene are announced with the roster; ScenePresence answers their records.
        var peers = ScenePresence.VisibleEntityIds(session, sceneKey);
        if ((roster.Count == 0 && peers.Count == 0) || session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0 ||
            !world.TryGetScene(sceneKey, out var scene) || scene.Kind != SceneKind.Generic)
            return response;
        var original = response.Frames[0].Packets[0];
        if (!TryAddPopulation(original, BinaryPrimitives.ReadInt32BigEndian(request[2..]), sceneKey, roster, out var populated, peers))
            return response;
        response = PeerInterest.Announce(session, sceneKey, peers, response);
        ConsoleLog.Info($"Game[{session.ConnectionId}] town NPCs announced in 0x{sceneKey:X8}: " +
            string.Join(", ", roster.Select(npc => npc.Label)) +
            (peers.Count > 0 ? $"; {peers.Count} player(s)" : string.Empty) + ".");
        var packets = response.Frames[0].Packets.ToArray();
        packets[0] = populated;
        return new([response.Frames[0] with { Packets = packets }, .. response.Frames.Skip(1)]);
    }

    /// <summary>1114 of a town guide script: request id, completion result and selector.</summary>
    private static GameProtocolResult Continue(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world)
    {
        if (request.Length != 14 || !Conversations.TryGetValue(session, out var conversation) ||
            BinaryPrimitives.ReadInt32BigEndian(request[10..]) != conversation.Selector)
            return response;
        Conversations.Remove(session);
        if (response.Frames.Count != 1 || response.Frames[0].Packets.Count != 1 ||
            response.Frames[0].Delay != TimeSpan.Zero || response.Frames[0].CanSend is not null ||
            response.Frames[0].Cancellation.CanBeCanceled)
            return response;
        var acknowledgement = response.Frames[0].Packets[0];
        if (acknowledgement.Length != 10 ||
            BinaryPrimitives.ReadUInt16BigEndian(acknowledgement) != (ushort)GameOpcode.ClientScriptCompletion ||
            !acknowledgement.AsSpan(2, 4).SequenceEqual(request.Slice(2, 4)) ||
            BinaryPrimitives.ReadInt32BigEndian(acknowledgement.AsSpan(6)) != 1)
            return response;
        var result = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (!TownGuideDialogue.TryGetSuccessor(conversation.Selector, result, out var successor))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] town guide {conversation.Selector} closed with {result}.");
            return response;
        }
        if (!ReferenceEquals(conversation.World, world) || session.AccountId != conversation.Account ||
            session.CharacterId != conversation.Character || session.CurrentSceneKey != conversation.Scene ||
            session.PendingSceneKey != 0 || session.OutstandingClientScript is not null || session.ClickMenuOpen ||
            session.PendingFarewellRemoval != 0 || !CityNpcRoster.TryFind(session, conversation.Scene, conversation.EntityId, out var npc) ||
            npc.Click != CityNpcClick.Script)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] town guide {conversation.Selector} result {result} not continued: session state changed.");
            return response;
        }
        session.OutstandingClientScript = successor;
        Conversations.AddOrUpdate(session, conversation with { Selector = successor });
        ConsoleLog.Info($"Game[{session.ConnectionId}] town guide {conversation.Selector} result {result}: script {successor} on {npc.Label} 0x{npc.EntityId:X8}.");
        // testing.progression retail: a topic that runs command 36 gets its target NPC in entity slot 2 (Game.Scenario.LocationMarkers).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) return new([response.Frames[0] with { Packets = [acknowledgement, Legacy.Server.Game.Scenario.LocationMarkers.GuideScriptStart(session, conversation.Scene, successor, npc.EntityId)] }]); else
        return new([response.Frames[0] with { Packets = [acknowledgement, BuildScriptStart(successor, npc.EntityId)] }]);
    }

    public static bool TryAddPopulation(byte[] sync, int sequence, int sceneKey, IReadOnlyList<CityNpc> roster,
        out byte[] populated, IReadOnlyList<int>? peers = null)
    {
        populated = sync;
        peers ??= [];
        if (roster.Count > MarkerLimit || roster.Count + peers.Count is 0 or > AnnouncementLimit || sync.Length < 21 ||
            BinaryPrimitives.ReadUInt16BigEndian(sync) != (ushort)GameOpcode.GameSync ||
            BinaryPrimitives.ReadInt32BigEndian(sync.AsSpan(2)) != sequence ||
            BinaryPrimitives.ReadInt32BigEndian(sync.AsSpan(6)) != 0 ||
            BinaryPrimitives.ReadInt32BigEndian(sync.AsSpan(10)) != sceneKey ||
            BinaryPrimitives.ReadUInt16BigEndian(sync.AsSpan(14)) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(sync.AsSpan(16)) != 0 ||
            sync[18] != 0)
            return false;
        var targets = sync[19];
        if (targets > TargetLimit || sync.Length != 21 + targets * 4)
            return false;
        if (roster.Select(npc => npc.EntityId).Distinct().Count() != roster.Count ||
            roster.Any(npc => (npc.EntityId & unchecked((int)0xFF000000)) != 0x01000000 || (npc.EntityId & 0xFFFFFF) == 0))
            return false;
        if (peers.Distinct().Count() != peers.Count ||
            peers.Any(peer => peer is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId))
            return false;
        var markers = roster.Where(npc => HasLegend(npc.RoleCode)).ToArray();
        var writer = new NetworkPacketWriter();
        writer.WriteBytes(sync.AsSpan(0, 14));
        writer.WriteUInt16(checked((ushort)(roster.Count + peers.Count)));
        foreach (var npc in roster)
            writer.WriteInt32(npc.EntityId);
        foreach (var peer in peers)
            writer.WriteInt32(peer);
        writer.WriteUInt16(0);
        writer.WriteByte((byte)markers.Length);
        foreach (var npc in markers)
        {
            writer.WriteInt32(npc.EntityId);
            writer.WriteInt16(npc.X);
            writer.WriteInt16(npc.Z);
            writer.WriteUInt16(npc.RoleCode);
            writer.WriteByte(0);
        }
        writer.WriteBytes(sync.AsSpan(19));
        populated = writer.ToArray();
        return true;
    }

    /// <summary>7602 with one class-01 entity parameter.</summary>
    public static byte[] BuildScriptStart(int selector, int entityId)
    {
        if (selector <= 0 || (entityId & unchecked((int)0xFF000000)) != 0x01000000)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var block = new List<byte> { 0x01, 0x01, 0x00 };
        block.AddRange(ClientScriptArguments.EncodeUnsigned((uint)entityId & 0xFFFFFF));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16((ushort)block.Count);
        writer.WriteBytes(block.ToArray());
        return writer.ToArray();
    }

    private static bool HasLegend(ushort role) => role is 1 or 2 or 3 or 5 or 6 or 7 or 8 or 100 or 214 or
        (>= 217 and <= 222) or 224 or 225 or 226 or 230 or (>= 236 and <= 240) or 247 or 248 or 252 or 253 or 254 or
        260 or 263 or 264 or 278 or 280;

    private static byte SceneForce(int sceneKey) => (byte)(sceneKey >> 8);
}
