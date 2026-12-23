using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the House Loom's Sew.</summary>
public static class LoomSewWireCodec
{
    public const ushort SewTask = 289;

    /// <summary>The recipe bitmap's bytes: exactly what the panel copies.</summary>
    public const int BitmapLength = 512;

    /// <summary>The material entries of the list.</summary>
    public const int MaterialEntries = 110;

    /// <summary>The three bytes only the Chi panel reads.</summary>
    public const int ChiBytes = 3;

    public const int SewListLength = ForgeWireCodec.ListHeaderLength + 4 + LoomWireCodec.Groups * LoomWireCodec.GroupLength + 4 +
        BitmapLength + MaterialEntries * 3 + ChiBytes + 1 + 4 + 22;

    public const int ActionLength = 32;
    public const int ActionBodyLength = 17;

    /// <summary>The action's kind of a cloth and a base piece.</summary>
    public const byte ClothKind = 1;

    /// <summary>The outcomes the server sends: a success, a failure that used the cloth, a failure that kept it.</summary>
    public const uint Success = 1, ClothUsed = 2, ClothKept = 3;

    public sealed record SewAction(int Sequence, ushort Task, byte Mode, int Target, byte Group, byte Position, ushort Key, byte Kind,
        ushort I, uint J, ushort K, uint L);

    public static byte[] BuildSewList(int sequence, IReadOnlyList<IReadOnlyList<LoomWireCodec.GearRecord>> groups, IReadOnlyList<byte> worn,
        IEnumerable<ushort> keys, IReadOnlyList<(ushort Item, int Held)> materials, int ore, long gold, ForgeWireCodec.Profile profile,
        uint nonce)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(worn);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(profile);
        if (groups.Count != LoomWireCodec.Groups || worn.Count != LoomWireCodec.Groups)
            throw new ArgumentException("A Sew list holds five groups.", nameof(groups));
        if (groups.Any(group => group is null || group.Count > LoomWireCodec.RowsPerGroup || group.Any(row => row.Id == 0)) ||
            Enumerable.Range(0, LoomWireCodec.Groups).Any(group => worn[group] > groups[group].Count))
            throw new ArgumentOutOfRangeException(nameof(groups), "At most 90 rows a group, none with id 0, the worn row among them.");
        var bitmap = new byte[BitmapLength];
        foreach (var key in keys)
        {
            if (key >> 3 >= BitmapLength)
                throw new ArgumentOutOfRangeException(nameof(keys), "A recipe's bit lies past the panel's 512 bytes.");
            bitmap[key >> 3] |= (byte)(1 << (key & 7));
        }
        if (materials.Count > MaterialEntries || materials.Any(material => material.Item == 0 || material.Held <= 0) ||
            materials.Select(material => material.Item).Distinct().Count() != materials.Count)
            throw new ArgumentOutOfRangeException(nameof(materials), "At most 110 distinct materials, each held at least once.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(SewTask);
        writer.WriteUInt16(SewListLength - ForgeWireCodec.ListHeaderLength);
        writer.WriteInt32(LoomWireCodec.Capacity);
        Span<byte> record = stackalloc byte[LoomWireCodec.RecordLength];
        for (var group = 0; group < LoomWireCodec.Groups; group++)
        {
            writer.WriteByte(worn[group]);
            for (var row = 0; row < LoomWireCodec.RowsPerGroup; row++)
            {
                if (row < groups[group].Count)
                    groups[group][row].Write(record);
                else
                    record.Clear();
                writer.WriteBytes(record);
                writer.WriteByte(0);
            }
        }
        writer.WriteInt32(BitmapLength);
        writer.WriteBytes(bitmap);
        for (var index = 0; index < MaterialEntries; index++)
        {
            writer.WriteUInt16(index < materials.Count ? materials[index].Item : (ushort)0);
            writer.WriteByte(index < materials.Count ? checked((byte)Math.Min(materials[index].Held, byte.MaxValue)) : (byte)0);
        }
        for (var index = 0; index < ChiBytes; index++)
            writer.WriteByte(0);
        writer.WriteByte(checked((byte)Math.Clamp(ore, 0, byte.MaxValue)));
        writer.WriteUInt32(checked((uint)Math.Clamp(gold, 0, uint.MaxValue)));
        writer.WriteByte(profile.Technology);
        writer.WriteByte(profile.CraftingSkill);
        writer.WriteUInt16(profile.Experience);
        writer.WriteByte(profile.TechnologyBonus);
        writer.WriteByte(profile.Tier);
        writer.WriteUInt32(profile.Offset);
        writer.WriteUInt16(0);
        writer.WriteUInt32(unchecked((uint)sequence));
        writer.WriteUInt16(0);
        writer.WriteUInt32(nonce);
        var packet = writer.ToArray();
        if (packet.Length != SewListLength)
            throw new InvalidOperationException("The Loom's sew list has an invalid wire length.");
        return packet;
    }

    /// <summary>The Sew action: exactly 32 bytes of opcode 0A03 with len 17; false for anything else.</summary>
    public static bool TryParseSewAction(ReadOnlySpan<byte> packet, out SewAction action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionBodyLength)
            return false;
        action = new SewAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), BinaryPrimitives.ReadUInt16BigEndian(packet[6..]),
            packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], packet[16],
            BinaryPrimitives.ReadUInt16BigEndian(packet[17..]), packet[19], BinaryPrimitives.ReadUInt16BigEndian(packet[20..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[22..]), BinaryPrimitives.ReadUInt16BigEndian(packet[26..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[28..]));
        return true;
    }
}
