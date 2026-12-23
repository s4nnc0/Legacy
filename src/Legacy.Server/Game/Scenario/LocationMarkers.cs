using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>The location markers of script commands 35 and 36 under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
public static class LocationMarkers
{
    /// <summary>C2S / S2C 0B07 (command 35).</summary>
    public const ushort RoleRequest = 0x0B07;

    /// <summary>C2S / S2C 0B08 (command 36).</summary>
    public const ushort EntityRequest = 0x0B08;

    /// <summary>C2S 0B07 with its opcode.</summary>
    public const int RoleRequestLength = 8;

    /// <summary>C2S 0B08 with its opcode.</summary>
    public const int EntityRequestLength = 10;

    /// <summary>The HUD minimap's marker slots; a pair beyond them is dropped by the client.</summary>
    public const int MaximumPairs = 6;

    /// <summary>S2C 0B07 / 0B08 of len 8 with the opcode: {sequence, result}, read without any call.</summary>
    public const int ShortReplyLength = 10;

    /// <summary>S2C 0B08 with the position and n = 0: len 17 with the opcode.</summary>
    public const int EntityReplyLength = 19;

    /// <summary>The result of S2C 0B08 without a position.</summary>
    public const int Refusal = -1;

    /// <summary>Command 36's targets of the town guide topics: the role of the NPC whose position the topic shows.</summary>
    public static IReadOnlyDictionary<int, ushort> GuideTargets { get; } = new Dictionary<int, ushort>
    {
        [TownGuideDialogue.MarshalRole] = 7,
        [TownGuideDialogue.ClerkRole] = CityNpcRoster.ClerkRole,
        [TownGuideDialogue.Quests] = CityNpcRoster.ClerkRole,
        [TownGuideDialogue.MessengerRole] = CityNpcRoster.MessengerRole,
        [TownGuideDialogue.SergeantRole] = 238,
        [TownGuideDialogue.MeleeReceptionistRole] = 254,
        [TownGuideDialogue.TailorTopic] = 2,
        [TownGuideDialogue.MerchantTopic] = 3,
        [TownGuideDialogue.BlacksmithTopic] = 1,
        [TownGuideDialogue.AntiqueDealerTopic] = 5,
        [TownGuideDialogue.AdministratorTopic] = 230,
        [TownGuideDialogue.BeauticianTopic] = CityNpcRoster.BeauticianRole,
        [TownGuideDialogue.PeachNymphTopic] = CityNpcRoster.PeachNymphRole,
    };

    /// <summary>C2S 0B07 of 8 bytes and C2S 0B08 of 10 bytes: true with the reply in <paramref name="result"/>.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(world);
        result = GameProtocolResult.None;
        if (packet.Length < 2)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == RoleRequest && packet.Length == RoleRequestLength)
        {
            var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
            var role = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
            var pairs = PairsOf(Roster(session, world), role);
            ConsoleLog.Info($"Game[{session.ConnectionId}] location marker 0B07 (seq {sequence}, role {role}) in " +
                $"0x{session.CurrentSceneKey:X8}: {pairs.Count} pair(s).");
            result = GameProtocolResult.One(BuildRoleReply(sequence, pairs));
            return true;
        }
        if (opcode == EntityRequest && packet.Length == EntityRequestLength)
        {
            var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
            var entity = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
            var npc = entity == 0 ? null : Roster(session, world).FirstOrDefault(candidate => candidate.EntityId == entity);
            var shown = npc is not null && npc.X >= 0 && npc.Z >= 0;
            ConsoleLog.Info($"Game[{session.ConnectionId}] location marker 0B08 (seq {sequence}, entity 0x{entity:X8}) in " +
                $"0x{session.CurrentSceneKey:X8}: {(shown ? $"{npc!.Label} at {npc.X}, {npc.Z}" : "not in the scene, refused")}.");
            result = GameProtocolResult.One(shown
                ? BuildEntityReply(sequence, npc!.EntityId, (ushort)npc.X, (ushort)npc.Z)
                : BuildRefusal(sequence));
            return true;
        }
        return false;
    }

    /// <summary>The roster of the session's scene.</summary>
    private static IReadOnlyList<CityNpc> Roster(GameSessionContext session, WorldSnapshot world) =>
        session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0 ||
        !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.Generic
            ? []
            : CityNpcRoster.ForSession(session, scene.Key);

    public static IReadOnlyList<(ushort X, ushort Z)> PairsOf(IReadOnlyList<CityNpc> roster, ushort role)
    {
        ArgumentNullException.ThrowIfNull(roster);
        if (role == 0)
            return [];
        return [.. roster.Where(npc => npc.RoleCode == role && npc.X >= 0 && npc.Z >= 0).Take(MaximumPairs)
            .Select(npc => ((ushort)npc.X, (ushort)npc.Z))];
    }

    /// <summary>
    /// S2C 0B07: <c>0B 07 | u32 sequence | i32 0 | k × (u16 x, u16 z)</c>, 10 + 4k bytes, 0 ≤ k ≤ <see cref="MaximumPairs"/>.
    /// </summary>
    public static byte[] BuildRoleReply(int sequence, IReadOnlyList<(ushort X, ushort Z)> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        if (pairs.Count > MaximumPairs)
            throw new ArgumentOutOfRangeException(nameof(pairs), $"S2C 0B07 carries at most {MaximumPairs} pairs.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(RoleRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        foreach (var (x, z) in pairs)
        {
            writer.WriteUInt16(x);
            writer.WriteUInt16(z);
        }
        var reply = writer.ToArray();
        if (reply.Length != ShortReplyLength + 4 * pairs.Count)
            throw new InvalidOperationException($"S2C 0B07 of {reply.Length} bytes: the client takes only 10 + 4k.");
        return reply;
    }

    /// <summary>S2C 0B08 with the position: <c>0B 08 | u32 sequence | i32 0 | u32 entity | u16 x | u16 z | u8 0</c>, 19 bytes.</summary>
    public static byte[] BuildEntityReply(int sequence, int entity, ushort x, ushort z)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(EntityRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(entity);
        writer.WriteUInt16(x);
        writer.WriteUInt16(z);
        writer.WriteByte(0);
        var reply = writer.ToArray();
        if (reply.Length != EntityReplyLength)
            throw new InvalidOperationException($"S2C 0B08 of {reply.Length} bytes: the client takes only 10 or 19 + 6n.");
        return reply;
    }

    /// <summary>S2C 0B08 without a position: <c>0B 08 | u32 sequence | FF FF FF FF</c>, 10 bytes, read without any call.</summary>
    public static byte[] BuildRefusal(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(EntityRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(Refusal);
        var reply = writer.ToArray();
        if (reply.Length != ShortReplyLength)
            throw new InvalidOperationException($"S2C 0B08 of {reply.Length} bytes: the client takes only 10 or 19 + 6n.");
        return reply;
    }

    /// <summary>7602 of a town guide topic.</summary>
    public static byte[] GuideScriptStart(GameSessionContext session, int sceneKey, int selector, int guideEntity)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!GuideTargets.TryGetValue(selector, out var role) ||
            CityNpcRoster.ForSession(session, sceneKey).FirstOrDefault(npc => npc.RoleCode == role) is not { } target)
            return CityNpcPopulation.BuildScriptStart(selector, guideEntity);
        return BuildScriptStart(selector, guideEntity, target.EntityId);
    }

    /// <summary>7602 with two class-01 entities: slot 0 and slot 2.</summary>
    public static byte[] BuildScriptStart(int selector, int slot0Entity, int slot2Entity)
    {
        if (selector <= 0 || (slot0Entity & unchecked((int)0xFF000000)) != 0x01000000 ||
            (slot2Entity & unchecked((int)0xFF000000)) != 0x01000000 || (slot2Entity & 0xFFFFFF) == 0)
            throw new ArgumentOutOfRangeException(nameof(slot2Entity));
        var block = new List<byte> { 0x01, 0x01, 0x00 };
        block.AddRange(ClientScriptArguments.EncodeUnsigned((uint)slot0Entity & 0xFFFFFF));
        block.AddRange([0x21, 0x01, 0x00]);
        block.AddRange(ClientScriptArguments.EncodeUnsigned((uint)slot2Entity & 0xFFFFFF));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16((ushort)block.Count);
        writer.WriteBytes(block.ToArray());
        return writer.ToArray();
    }
}
