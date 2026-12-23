using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of Force to leave (<see cref="RoomCommands"/>).</summary>
public static class RoomCommandsWire
{
    /// <summary>Force to leave and its reply.</summary>
    public const ushort RemoveRequest = 0x0812;

    /// <summary>A player was forced to leave.</summary>
    public const ushort RemovedPush = 0x6D0D;

    /// <summary>The bytes of a 0812 request.</summary>
    public const int RemoveRequestLength = 14;

    /// <summary>The bytes of a name before its NUL.</summary>
    public const int NameBytes = 30;

    /// <summary>The room and the row id of a 0812; false for any other packet.</summary>
    public static bool TryReadRemove(ReadOnlySpan<byte> packet, out int room, out int character)
    {
        room = character = 0;
        if (packet.Length != RemoveRequestLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != RemoveRequest)
            return false;
        room = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        character = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
        return true;
    }

    /// <summary>0812 [seq][-1]: the client frees its latch and nothing changes.</summary>
    public static byte[] BuildRefused(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(RemoveRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(-1);
        return writer.ToArray();
    }

    /// <summary>0812 [seq][0][room][id][origin][name][00] to the leader: text 0x70286 with the name.</summary>
    public static byte[] BuildRemoved(int sequence, int room, int character, ushort origin, string name)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(RemoveRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        WriteWho(writer, room, character, origin, name);
        return writer.ToArray();
    }

    /// <summary>6D0D to a player of the room; <paramref name="descriptor"/> is empty only for the one who was removed.</summary>
    public static byte[] BuildRemovedPush(int room, int character, ushort origin, string name, ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length > ArenaWireCodec.MaximumDescriptorLength ||
            descriptor.IsEmpty != (character == GameWireCodec.PlayerEntityId))
            throw new ArgumentException("the descriptor is the whole room for the others and empty for the player removed", nameof(descriptor));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(RemovedPush);
        WriteWho(writer, room, character, origin, name);
        writer.WriteUInt16((ushort)descriptor.Length);
        writer.WriteBytes(descriptor);
        return writer.ToArray();
    }

    private static void WriteWho(NetworkPacketWriter writer, int room, int character, ushort origin, string name)
    {
        writer.WriteInt32(room);
        writer.WriteInt32(character);
        writer.WriteUInt16(origin);
        Span<byte> bytes = stackalloc byte[NameBytes];
        var written = 0;
        foreach (var rune in (name ?? "").EnumerateRunes())
        {
            if (rune.Value == 0 || written + rune.Utf8SequenceLength > NameBytes) break;
            written += rune.EncodeToUtf8(bytes[written..]);
        }
        writer.WriteBytes(bytes[..written]);
        writer.WriteByte(0);
    }
}
