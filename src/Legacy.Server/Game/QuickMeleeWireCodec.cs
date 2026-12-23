using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The Melee Receptionist's Quick Melee.</summary>
public static class QuickMeleeWireCodec
{
    public const ushort TypesRequest = 0x0817;
    public const ushort FindRequest = 0x0818;
    public const ushort CreateRequest = 0x0819;

    public const int TypeCount = 6;
    public const int EntryLength = 5;
    public const int MaximumEntriesLength = 0x24;

    /// <summary>The rows of the Select Melee panel.</summary>
    public const byte Capture = 0, Defeat = 1, Confront = 2, Search = 3, Destroy = 4, All = 5;

    /// <summary>One Select Melee row: its type and its two number columns.</summary>
    public readonly record struct TypeEntry(byte Type, ushort Battles, ushort Recruiting);

    public static byte[] BuildTypes(int sequence, IReadOnlyList<TypeEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count is 0 or > TypeCount || entries.Any(entry => entry.Type >= TypeCount))
            throw new ArgumentOutOfRangeException(nameof(entries));
        var writer = Begin(TypesRequest, sequence, 0);
        writer.WriteByte(0);
        writer.WriteUInt16((ushort)(entries.Count * EntryLength));
        foreach (var entry in entries)
        {
            writer.WriteByte(entry.Type);
            writer.WriteUInt16(entry.Battles);
            writer.WriteUInt16(entry.Recruiting);
        }
        return writer.ToArray();
    }

    /// <summary>0818 reply: the room of the chosen type the player joins, or 0 for none (0x70442).</summary>
    public static byte[] BuildFound(int sequence, byte type, int roomId)
    {
        var writer = Begin(FindRequest, sequence, 0);
        writer.WriteByte(type);
        writer.WriteInt32(roomId);
        return writer.ToArray();
    }

    /// <summary>The answer to 0819.</summary>
    public static byte[] BuildCreated(int sequence, int roomId) => ArenaWireCodec.BuildCreate(sequence, roomId);

    /// <summary>A 207-byte 0803 configuration for a Melee created from Quick Melee.</summary>
    public static byte[] BuildRequestConfiguration(byte ownForce, byte enemyForce, byte battlefield, byte map)
    {
        var request = new byte[ArenaWireCodec.RequestConfigurationLength];
        request[4] = 1;
        request[ArenaWireCodec.ModeOffset] = PvpKind.Melee.RoomMode;
        request[ArenaWireCodec.OwnForceOffset] = ownForce;
        request[ArenaWireCodec.EnemyForceOffset] = enemyForce;
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(10), 1);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(14), 0xB4);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(18), 0xB4);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(44), 0xFD20);
        request[ArenaWireCodec.MapOffset] = map;
        request[ArenaWireCodec.MapOffset + 1] = 0xFF;
        request[ArenaWireCodec.CapacityOffset] = ArenaWireCodec.TeamCapacity;
        request[ArenaWireCodec.CapacityOffset + 1] = ArenaWireCodec.TeamCapacity;
        request[ArenaWireCodec.TierOffset] = ArenaWireCodec.MusouTier;
        request[ArenaWireCodec.BattlefieldOffset] = battlefield;
        request[ArenaWireCodec.VictoryConditionOffset] = PvpKind.Variant;
        request[205] = 0xFF;
        return request;
    }

    private static NetworkPacketWriter Begin(ushort opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
