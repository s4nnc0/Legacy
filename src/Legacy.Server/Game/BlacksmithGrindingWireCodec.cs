using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Expert Grinding on the wire.</summary>
public static class BlacksmithGrindingWireCodec
{
    public const ushort ExpertGrindingTask = 383;
    public const int UnableToProcess = BlacksmithWireCodec.UnableToProcess;

    /// <summary>The token of the equipped copy.</summary>
    public const byte EquippedToken = 0;

    public const int EmptyListLength = 53;
    public const int ListHeaderLength = 14;
    public const int ActionLength = 30;
    public const ushort ActionPayloadLength = 15;
    public const int ResultLength = 103;
    public const ushort ResultInnerLength = 89;

    public const uint OutcomeRisen = 1;

    /// <summary>Ore, the item a Grinding takes (LoadData item 174).</summary>
    public const ushort OreItem = 174;

    /// <summary>c and d of the list.</summary>
    public const byte Technology = 190;

    public const byte CraftingSkill = 50;

    /// <summary>g of the list: no rank 0..5 is above it, so the rate is never cut to 1..4 %.</summary>
    public const byte ForgeTier = 6;

    /// <summary>C of the result's first skill track: at 50 the client says the skill is at its maximum and closes.</summary>
    public const byte SkillMaximum = 50;

    /// <summary>a of the list under blacksmithCost free: the Ore of the last rank, so no row is greyed with 7:928.</summary>
    public const byte FreeOreHeld = 24;

    /// <summary>Ore needed by the copy's rank 0..4.</summary>
    private static readonly byte[] OreByRank = [2, 4, 6, 12, 24];

    public sealed record GrindAction(int Sequence, byte Mode, int Target, byte Token, ushort Orb, ushort I, uint J, ushort K, uint L);

    /// <summary>The Ore a Grinding of a copy of <paramref name="rank"/> (0-based, 0..4) takes and the confirm names (7:1263).</summary>
    public static int OreNeeded(byte rank) =>
        rank < OreByRank.Length ? OreByRank[rank] : throw new ArgumentOutOfRangeException(nameof(rank));

    /// <summary>The temper capacity after a Grinding: +4 when the new rank (0-based) is at most 3, else at least 24.</summary>
    public static byte CapacityAfter(byte capacity, byte newRank) =>
        newRank <= 3 ? unchecked((byte)(capacity + 4)) : Math.Max(capacity, (byte)24);

    /// <summary>
    /// The rate the confirm shows: s = c + d; with rank (the native catalog byte +4) above g clamp(s / (20·rank), 1, 4), else clamp(s / 2 −
    /// 5·rank, 20, 90).
    /// </summary>
    public static int RatePercent(int rank, byte technology, byte skill, byte tier, bool communal)
    {
        var sum = technology + skill;
        var rate = rank > tier ? Math.Clamp(sum / (20 * rank), 1, 4) : Math.Clamp(sum / 2 - 5 * rank, 20, 90);
        return communal ? rate / 3 : rate;
    }

    /// <summary>
    /// The list: every row's record with its token (<see cref="EquippedToken"/> for the equipped copy), the Ore and gold held, the nonce.
    /// </summary>
    public static byte[] BuildList(int sequence, IReadOnlyList<(byte Token, ArmoryRosterEntry Entry)> rows, byte oreHeld, long gold,
        uint nonce)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "A Grinding list holds at most 71 records.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(ExpertGrindingTask);
        writer.WriteUInt16(checked((ushort)(EmptyListLength - ListHeaderLength + rows.Count * ArmoryWireCodec.RecordLength)));
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteBytes(new byte[7]);
        foreach (var (token, entry) in rows)
        {
            var record = ArmoryWireCodec.BuildRecord(token == EquippedToken ? (byte)1 : token, entry);
            record[0] = token;
            writer.WriteBytes(record);
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        writer.WriteByte(oreHeld);
        writer.WriteUInt32(checked((uint)Math.Clamp(gold, 0, uint.MaxValue)));
        writer.WriteByte(Technology);
        writer.WriteByte(CraftingSkill);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        writer.WriteByte(ForgeTier);
        writer.WriteUInt32(0);
        writer.WriteUInt16(0);
        writer.WriteUInt32(unchecked((uint)sequence));
        writer.WriteUInt16(0);
        writer.WriteUInt32(nonce);
        var packet = writer.ToArray();
        if (packet.Length != EmptyListLength + rows.Count * ArmoryWireCodec.RecordLength)
            throw new InvalidOperationException("The Grinding list has an invalid wire length.");
        return packet;
    }

    /// <summary>The 30-byte action of len 15 for task 383; anything else is not one.</summary>
    public static bool TryParseAction(ReadOnlySpan<byte> packet, out GrindAction action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != ExpertGrindingTask ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionPayloadLength)
            return false;
        action = new GrindAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]),
            packet[15], BinaryPrimitives.ReadUInt16BigEndian(packet[16..]), BinaryPrimitives.ReadUInt16BigEndian(packet[18..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[20..]), BinaryPrimitives.ReadUInt16BigEndian(packet[24..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[26..]));
        return true;
    }

    /// <summary>
    /// The result of a Grinding: outcome 1, no special, the Ore used, no gold, the skill at its maximum, the copy after it.
    /// </summary>
    public static byte[] BuildResult(int sequence, ArmoryRosterEntry updated, byte oreUsed)
    {
        ArgumentNullException.ThrowIfNull(updated);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(ExpertGrindingTask);
        writer.WriteUInt16(ResultInnerLength);
        writer.WriteUInt32(OutcomeRisen);
        writer.WriteUInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(oreUsed);
        writer.WriteUInt32(0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(SkillMaximum);
        writer.WriteUInt16(0);
        writer.WriteBytes(new byte[14]);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteBytes(new byte[7]);
        writer.WriteBytes(ArmoryWireCodec.BuildRecord(1, updated).AsSpan(1));
        var packet = writer.ToArray();
        if (packet.Length != ResultLength)
            throw new InvalidOperationException("The Grinding result has an invalid wire length.");
        return packet;
    }

    public static byte[] BuildRefusal(int sequence) =>
        BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, UnableToProcess, ExpertGrindingTask);
}
