using System.Text;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Encodes the owned roster notification consumed by the native House panels.</summary>
public static class LieutenantRosterCodec
{
    public const ushort Opcode = 0x7001;
    public const int HouseSlotLimit = 8;

    public static byte[] Build(int sequence, LieutenantHouse lieutenants)
    {
        ArgumentNullException.ThrowIfNull(lieutenants);
        var entries = LieutenantHouse.SweepEntityIds()
            .Select(entityId => (EntityId: entityId, Slot: lieutenants.SweepIndex(entityId)))
            .Where(entry => entry.Slot is >= 0 and < HouseSlotLimit)
            .DistinctBy(entry => entry.Slot)
            .OrderBy(entry => entry.Slot)
            .ToArray();

        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Opcode);
        writer.WriteInt32(sequence);
        var padded = LieutenantHouse.PadRosterSlots ? HouseSlotLimit : entries.Length;
        writer.WriteByte(checked((byte)padded));
        foreach (var entry in entries)
        {
            writer.WriteByte(checked((byte)entry.Slot));
            writer.WriteNullTerminatedUtf8(BoundedName(lieutenants.NameFor(entry.EntityId)));

            writer.WriteByte(lieutenants.CharFlagFor(entry.EntityId));
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteUInt16(0);
            writer.WriteByte(LieutenantHouse.CharFlag2());
            writer.WriteUInt16(0);
            writer.WriteUInt16(0);
            writer.WriteUInt16(0);
            writer.WriteByte(0);
            writer.WriteUInt16(0);
            writer.WriteByte(LieutenantHouse.Variant());
            writer.WriteByte(0);
            writer.WriteUInt16(checked((ushort)lieutenants.CharacterIdFor(entry.EntityId)));
            writer.WriteByte(0);
        }
        for (var empty = entries.Length; empty < padded; empty++)
        {
            writer.WriteByte(0xFF);
            writer.WriteNullTerminatedUtf8(string.Empty);
            writer.WriteBytes(new byte[20]);
        }
        return writer.ToArray();
    }

    private static string BoundedName(string value)
    {
        var name = new StringBuilder(30);
        var byteCount = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value == 0 || byteCount + rune.Utf8SequenceLength > 30)
                break;
            name.Append(rune.ToString());
            byteCount += rune.Utf8SequenceLength;
        }
        return name.ToString();
    }
}
