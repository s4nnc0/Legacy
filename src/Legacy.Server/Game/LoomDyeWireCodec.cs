using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the House Loom's Dye.</summary>
public static class LoomDyeWireCodec
{
    public const int DyeEntries = 3;
    public const int DyeListLength = ForgeWireCodec.ListHeaderLength + 4 + LoomWireCodec.Groups * LoomWireCodec.GroupLength +
        DyeEntries * 3 + LoomWireCodec.TailLength;

    /// <summary>The outcomes of the result.</summary>
    public const uint Success = 1, KeptDye = 2, UnexpectedColour = 3, ConcentratedDye = 4;

    public static byte[] BuildDyeList(int sequence, IReadOnlyList<IReadOnlyList<LoomWireCodec.GearRecord>> groups, IReadOnlyList<byte> worn,
        IReadOnlyList<(ushort Item, int Held)> dyes, int ore, long gold, ForgeWireCodec.Profile profile, uint nonce) =>
        BuildDyeList(sequence, LoomDyeRules.DyeTask, groups, worn, dyes, ore, gold, profile, nonce);

    /// <summary>The list for <paramref name="task"/>: 287 at home, 296 of the Communal Loom.</summary>
    public static byte[] BuildDyeList(int sequence, ushort task, IReadOnlyList<IReadOnlyList<LoomWireCodec.GearRecord>> groups, IReadOnlyList<byte> worn,
        IReadOnlyList<(ushort Item, int Held)> dyes, int ore, long gold, ForgeWireCodec.Profile profile, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(worn);
        ArgumentNullException.ThrowIfNull(dyes);
        ArgumentNullException.ThrowIfNull(profile);
        if (groups.Count != LoomWireCodec.Groups || worn.Count != LoomWireCodec.Groups)
            throw new ArgumentException("A Loom list holds five groups.", nameof(groups));
        if (groups.Any(group => group is null || group.Count > LoomWireCodec.RowsPerGroup || group.Any(row => row.Id == 0)) ||
            Enumerable.Range(0, LoomWireCodec.Groups).Any(group => worn[group] > groups[group].Count))
            throw new ArgumentOutOfRangeException(nameof(groups), "At most 90 rows a group, none with id 0, the worn row among them.");
        if (dyes.Count > DyeEntries || dyes.Any(dye => dye.Held <= 0))
            throw new ArgumentOutOfRangeException(nameof(dyes), "At most three held dyes, each held at least once.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(DyeListLength - ForgeWireCodec.ListHeaderLength);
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
        for (var index = 0; index < DyeEntries; index++)
        {
            writer.WriteUInt16(index < dyes.Count ? dyes[index].Item : (ushort)0);
            writer.WriteByte(index < dyes.Count ? checked((byte)Math.Min(dyes[index].Held, byte.MaxValue)) : (byte)0);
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
        if (packet.Length != DyeListLength)
            throw new InvalidOperationException("The Loom's dye list has an invalid wire length.");
        return packet;
    }

    /// <summary>The result of a dye (outcome 1..4); <paramref name="record"/> is the piece after the attempt.</summary>
    public static byte[] BuildDyeResult(int sequence, uint outcome, int oreUsed, byte skill, LoomWireCodec.GearRecord record) =>
        BuildDyeResult(sequence, LoomDyeRules.DyeTask, outcome, oreUsed, 0, skill, record);

    /// <summary>The result for <paramref name="task"/> (287, or 296 of the Communal Loom) with the gold used (7:938 above 0).</summary>
    public static byte[] BuildDyeResult(int sequence, ushort task, uint outcome, int oreUsed, long goldUsed, byte skill, LoomWireCodec.GearRecord record)
    {
        if (outcome is < Success or > ConcentratedDye)
            throw new ArgumentOutOfRangeException(nameof(outcome));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(LoomWireCodec.ResultLength - ForgeWireCodec.ListHeaderLength);
        writer.WriteUInt32(outcome);
        writer.WriteByte(checked((byte)Math.Clamp(oreUsed, 0, byte.MaxValue)));
        // The gold used: 0 at home.
        writer.WriteUInt32(checked((uint)Math.Clamp(goldUsed, 0, uint.MaxValue)));
        // Skill track 0 (weapons): nothing.
        writer.WriteBytes(new byte[7]);
        // Skill track 1 (gear): no experience (A, B), the level C at the client's maximum (7:1048), D.
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(skill);
        writer.WriteUInt16(0);
        // Skill track 2 (items): nothing; no title.
        writer.WriteBytes(new byte[7]);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        Span<byte> bytes = stackalloc byte[LoomWireCodec.RecordLength];
        record.Write(bytes);
        writer.WriteBytes(bytes);
        writer.WriteByte(0);
        var packet = writer.ToArray();
        if (packet.Length != LoomWireCodec.ResultLength)
            throw new InvalidOperationException("The Loom's dye result has an invalid wire length.");
        return packet;
    }
}
