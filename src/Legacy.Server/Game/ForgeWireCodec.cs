using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of Add Element and of the Antiques Dealer's Ore.</summary>
public static class ForgeWireCodec
{
    public const ushort AddElementTask = 291;
    public const ushort ChiTask = 454; // Own-house native Chi task; 455 is communal
    public const ushort OreTask = 292;
    public const int ListHeaderLength = 14;
    public const int EmptyListLength = 68;
    public const int ActionLength = 30;
    public const int ResultLength = 103;
    public const int OreListLength = 24;
    public const int OrePurchaseLength = 22;
    public const int OreResultLength = 18;

    /// <summary>The list's capacity X: the Armory's 4, as the Temper list shows it.</summary>
    public const int Capacity = ClientWeaponCatalog.ArmoryStorageCapacity;

    public const byte OrbEntries = 5;

    public sealed record Profile(byte Technology, byte CraftingSkill, ushort Experience, byte TechnologyBonus, byte Tier, uint Offset);

    public sealed record Action(int Sequence, ushort Task, byte Mode, int Target, byte Token, ushort Orb, ushort I, uint J, ushort K, uint L);

    public sealed record OrePurchase(int Sequence, byte Mode, int Target, uint Reserved, ushort Item, byte Quantity);

    public static byte[] BuildList(int sequence, ushort task, IReadOnlyList<ArmoryRosterEntry> rows,
        IReadOnlyList<(ushort Orb, int Held)> orbs, int ore, long gold, Profile profile, uint nonce)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(orbs);
        ArgumentNullException.ThrowIfNull(profile);
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "An Add Element list holds at most 71 records.");
        if (orbs.Count > OrbEntries || orbs.Any(orb => orb.Held <= 0))
            throw new ArgumentOutOfRangeException(nameof(orbs), "At most five held orbs, each held at least once.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(checked((ushort)(EmptyListLength - ListHeaderLength + rows.Count * ArmoryWireCodec.RecordLength)));
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(Capacity);
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(BlacksmithWireCodec.TokenFor(index), rows[index]));
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        for (var index = 0; index < OrbEntries; index++)
        {
            writer.WriteUInt16(index < orbs.Count ? orbs[index].Orb : (ushort)0);
            writer.WriteByte(index < orbs.Count ? checked((byte)Math.Min(orbs[index].Held, byte.MaxValue)) : (byte)0);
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
        return writer.ToArray();
    }

    public static bool TryParseAction(ReadOnlySpan<byte> packet, out Action action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionLength - 15)
            return false;
        action = new Action(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), BinaryPrimitives.ReadUInt16BigEndian(packet[6..]),
            packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], BinaryPrimitives.ReadUInt16BigEndian(packet[16..]),
            BinaryPrimitives.ReadUInt16BigEndian(packet[18..]), BinaryPrimitives.ReadUInt32BigEndian(packet[20..]),
            BinaryPrimitives.ReadUInt16BigEndian(packet[24..]), BinaryPrimitives.ReadUInt32BigEndian(packet[26..]));
        return true;
    }

    /// <summary>The result; <paramref name="record"/> is the weapon after the attempt (its token is not sent).</summary>
    public static byte[] BuildResult(int sequence, ushort task, uint outcome, int oreUsed, long goldUsed, byte skill,
        ArmoryRosterEntry record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (outcome > 3)
            throw new ArgumentOutOfRangeException(nameof(outcome));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt16(ResultLength - ListHeaderLength);
        writer.WriteUInt32(outcome);
        writer.WriteUInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(checked((byte)Math.Clamp(oreUsed, 0, byte.MaxValue)));
        writer.WriteUInt32(checked((uint)Math.Clamp(goldUsed, 0, uint.MaxValue)));
        // Skill track 0: no experience (A, B), the level C at the client's maximum, D.
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(skill);
        writer.WriteUInt16(0);
        writer.WriteBytes(new byte[14]);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteBytes(new byte[7]);
        writer.WriteBytes(ArmoryWireCodec.BuildRecord(1, record).AsSpan(1));
        return writer.ToArray();
    }

    public static byte[] BuildOreList(int sequence, long legacyPoints, uint price, int held)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(OreTask);
        writer.WriteUInt32(checked((uint)Math.Clamp(legacyPoints, 0, uint.MaxValue)));
        writer.WriteUInt32(price);
        writer.WriteUInt32(checked((uint)Math.Clamp(held, 0, byte.MaxValue)));
        return writer.ToArray();
    }

    public static bool TryParseOrePurchase(ReadOnlySpan<byte> packet, out OrePurchase purchase)
    {
        purchase = null!;
        if (packet.Length != OrePurchaseLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != OreTask ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != OrePurchaseLength - 15)
            return false;
        purchase = new OrePurchase(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[15..]), BinaryPrimitives.ReadUInt16BigEndian(packet[19..]), packet[21]);
        return true;
    }

    public static byte[] BuildOreResult(int sequence, int result, long legacyPoints)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(OreTask);
        writer.WriteUInt16(4);
        writer.WriteUInt32(checked((uint)Math.Clamp(legacyPoints, 0, uint.MaxValue)));
        return writer.ToArray();
    }
}
