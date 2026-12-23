using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the House Loom's Add Element on gear.</summary>
public static class LoomWireCodec
{
    public const ushort ElementTask = 288;
    public const int Groups = ClientGearCatalog.GroupCount;
    public const int RowsPerGroup = ClientGearCatalog.RowsPerGroup;
    public const int RecordLength = 7;
    public const int GroupLength = 1 + RowsPerGroup * (RecordLength + 1);
    public const int ScrollEntries = 5;
    public const int TailLength = 27;
    public const int ElementListLength = ForgeWireCodec.ListHeaderLength + 4 + Groups * GroupLength + ScrollEntries * 3 + TailLength;
    public const int ActionLength = 31;
    public const int ActionBodyLength = 16;
    public const int ResultLength = ForgeWireCodec.ListHeaderLength + 42;

    /// <summary>The cape group: no row (capes take no element).</summary>
    public const byte CapeGroup = 4;

    /// <summary>The list's capacity X: the group's 90 rows.</summary>
    public const int Capacity = RowsPerGroup;

    /// <summary>The 7-byte gear record: id, colour (+2), not locked (+4 = 0), elemental durability (+5), element (+6), 0.</summary>
    public readonly record struct GearRecord(ushort Id, byte Colour, byte ElementalDurability, byte Element)
    {
        public void Write(Span<byte> target)
        {
            BinaryPrimitives.WriteUInt16BigEndian(target, Id);
            target[2] = Colour;
            target[3] = 0;
            target[4] = ElementalDurability;
            target[5] = Element;
            target[6] = 0;
        }
    }

    public sealed record Action(int Sequence, ushort Task, byte Mode, int Target, byte Group, byte Row, ushort Item, ushort I, uint J,
        ushort K, uint L);

    public static byte[] BuildElementList(int sequence, IReadOnlyList<IReadOnlyList<GearRecord>> groups, IReadOnlyList<byte> worn,
        IReadOnlyList<(ushort Item, int Held)> scrolls, int ore, long gold, ForgeWireCodec.Profile profile, uint nonce) =>
        BuildElementList(sequence, ElementTask, groups, worn, scrolls, ore, gold, profile, nonce);

    /// <summary>The list for <paramref name="task"/>: 288 at home, 297 of the Communal Loom.</summary>
    public static byte[] BuildElementList(int sequence, ushort task, IReadOnlyList<IReadOnlyList<GearRecord>> groups, IReadOnlyList<byte> worn,
        IReadOnlyList<(ushort Item, int Held)> scrolls, int ore, long gold, ForgeWireCodec.Profile profile, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(worn);
        ArgumentNullException.ThrowIfNull(scrolls);
        ArgumentNullException.ThrowIfNull(profile);
        if (groups.Count != Groups || worn.Count != Groups)
            throw new ArgumentException("A Loom list holds five groups.", nameof(groups));
        if (groups.Any(group => group is null || group.Count > RowsPerGroup || group.Any(row => row.Id == 0)) ||
            Enumerable.Range(0, Groups).Any(group => worn[group] > groups[group].Count))
            throw new ArgumentOutOfRangeException(nameof(groups), "At most 90 rows a group, none with id 0, the worn row among them.");
        if (scrolls.Count > ScrollEntries || scrolls.Any(scroll => scroll.Held <= 0))
            throw new ArgumentOutOfRangeException(nameof(scrolls), "At most five held scrolls, each held at least once.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(ElementListLength - ForgeWireCodec.ListHeaderLength);
        writer.WriteInt32(Capacity);
        Span<byte> record = stackalloc byte[RecordLength];
        for (var group = 0; group < Groups; group++)
        {
            writer.WriteByte(worn[group]);
            for (var row = 0; row < RowsPerGroup; row++)
            {
                if (row < groups[group].Count)
                    groups[group][row].Write(record);
                else
                    record.Clear();
                writer.WriteBytes(record);
                writer.WriteByte(0);
            }
        }
        for (var index = 0; index < ScrollEntries; index++)
        {
            writer.WriteUInt16(index < scrolls.Count ? scrolls[index].Item : (ushort)0);
            writer.WriteByte(index < scrolls.Count ? checked((byte)Math.Min(scrolls[index].Held, byte.MaxValue)) : (byte)0);
        }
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
        if (packet.Length != ElementListLength)
            throw new InvalidOperationException("The Loom list has an invalid wire length.");
        return packet;
    }

    public static bool TryParseAction(ReadOnlySpan<byte> packet, out Action action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionBodyLength)
            return false;
        action = new Action(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), BinaryPrimitives.ReadUInt16BigEndian(packet[6..]),
            packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], packet[16],
            BinaryPrimitives.ReadUInt16BigEndian(packet[17..]), BinaryPrimitives.ReadUInt16BigEndian(packet[19..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[21..]), BinaryPrimitives.ReadUInt16BigEndian(packet[25..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[27..]));
        return true;
    }

    /// <summary>The result; <paramref name="record"/> is the piece after the attempt.</summary>
    public static byte[] BuildResult(int sequence, ushort task, uint outcome, int oreUsed, long goldUsed, byte skill, GearRecord record)
    {
        if (outcome > 3)
            throw new ArgumentOutOfRangeException(nameof(outcome));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(ResultLength - ForgeWireCodec.ListHeaderLength);
        writer.WriteUInt32(outcome);
        writer.WriteByte(checked((byte)Math.Clamp(oreUsed, 0, byte.MaxValue)));
        writer.WriteUInt32(checked((uint)Math.Clamp(goldUsed, 0, uint.MaxValue)));
        // Skill track 0 (weapons): nothing.
        writer.WriteBytes(new byte[7]);
        // Skill track 1 (gear): no experience (A, B), the level C at the client's maximum, D.
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(skill);
        writer.WriteUInt16(0);
        // Skill track 2 (items): nothing; no title.
        writer.WriteBytes(new byte[7]);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        Span<byte> bytes = stackalloc byte[RecordLength];
        record.Write(bytes);
        writer.WriteBytes(bytes);
        writer.WriteByte(0);
        var packet = writer.ToArray();
        if (packet.Length != ResultLength)
            throw new InvalidOperationException("The Loom result has an invalid wire length.");
        return packet;
    }
}
