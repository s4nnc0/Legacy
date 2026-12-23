using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class FurnitureStorageWireCodec
{
    public const ushort TaskId = 136;
    public const int Target = 0x03000000;
    public const int Context = Target;
    public const int SelectionSuccessLength = 11;
    public const int DataSuccessLength = 16;
    public const int FailureLength = 10;
    public const int TransferAcknowledgementLength = 11;
    public const int MinimumSceneLoadResponseLength = 30;
    public const int SerializedVersionLength = 1;
    public const int HouseHeaderLength = 10;
    public const int FurnitureRecordLength = 21;
    public const int FurnitureSlotCount = 255;
    public const int SerializedRecordOffset = SerializedVersionLength + HouseHeaderLength;
    public const int SerializedLength =
        SerializedRecordOffset + (FurnitureRecordLength * FurnitureSlotCount);
    public const int MaximumChunkLength = 0x400;
    public const byte HouseTransferMode = 1;
    public const byte TransferStartTag = 1;
    public const byte FirstChunkIndex = 2;

    public static byte[] BuildHouseSceneLoad(
        int sequence,
        ReadOnlySpan<byte> houseHeader,
        IReadOnlyList<HouseFurnitureItem> items)
    {
        var descriptor = BuildEditorDescriptor(houseHeader, items);

        var writer = Begin(GameOpcode.SceneLoad, sequence, 0);

        writer.WriteUInt16(0);

        writer.WriteBytes(descriptor);
        writer.WriteUInt16(0); // Ancillary-byte count
        writer.WriteByte(byte.MaxValue); // Canonical absent-status flag
        writer.WriteByte(0); // Variable ancillary-record count
        writer.WriteByte(0);

        var packet = writer.ToArray();
        var expectedLength = MinimumSceneLoadResponseLength +
            (descriptor[11] * FurnitureRecordLength);
        if (packet.Length != expectedLength)
        {
            throw new InvalidOperationException(
                $"House scene-load response has length {packet.Length}, " +
                $"expected {expectedLength}.");
        }
        return packet;
    }

    public static byte[] BuildSelectionSuccess(int sequence)
    {
        var writer = Begin(GameOpcode.HouseFurnitureSelect, sequence, 0);
        // Native task 136 advances from 09:24 to 09:1C when this flag is zero.
        writer.WriteByte(0);
        return RequireLength(writer, SelectionSuccessLength);
    }

    public static byte[] BuildSelectionFailure(int sequence)
        => RequireLength(
            Begin(GameOpcode.HouseFurnitureSelect, sequence, -1),
            FailureLength);

    public static byte[] BuildDataSuccess(int sequence)
    {
        var writer = Begin(GameOpcode.HouseFurnitureData, sequence, 0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        return RequireLength(writer, DataSuccessLength);
    }

    public static byte[] BuildEditorEntryEvent()
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.HouseFurnitureEvent);
        writer.WriteInt32(0);
        writer.WriteByte(3);
        return RequireLength(writer, 7);
    }

    public static byte[] BuildDataFailure(int sequence)
        => RequireLength(
            Begin(GameOpcode.HouseFurnitureData, sequence, -1),
            FailureLength);

    public static byte[] BuildTransferAcknowledgement(
        GameOpcode opcode,
        int sequence,
        int status,
        byte transferTag)
    {
        if (opcode is not GameOpcode.DataTransferStart and not GameOpcode.DataTransferChunk)
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = Begin(opcode, sequence, status);
        // The client transfer manager uses 1 for the start acknowledgement, then the exact 0A:14 chunk index (2, 3...) for each chunk ack.
        writer.WriteByte(transferTag);
        return RequireLength(writer, TransferAcknowledgementLength);
    }

    public static bool IsPossibleSerializedLength(int length)
        => length == SerializedLength;

    public static bool TryDecodeLayout(
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> expectedHouseHeader,
        out IReadOnlyList<HouseFurnitureItem> items)
    {
        items = Array.Empty<HouseFurnitureItem>();
        if (payload.Length != SerializedLength ||
            expectedHouseHeader.Length != HouseHeaderLength ||
            payload[0] != 1 ||
            !payload.Slice(SerializedVersionLength, HouseHeaderLength)
                .SequenceEqual(expectedHouseHeader))
        {
            return false;
        }

        var decoded = new List<HouseFurnitureItem>();
        for (var slot = 0; slot < FurnitureSlotCount; slot++)
        {
            var record = payload.Slice(
                SerializedRecordOffset + slot * FurnitureRecordLength,
                FurnitureRecordLength);
            var templateId = BinaryPrimitives.ReadUInt16BigEndian(record[13..]);
            if (templateId == 0)
            {
                if (!IsZero(record[..HouseFurnitureItem.WirePrefixLength]) ||
                    record[12] is not 0 and not HouseFurnitureItem.StoredOrientation ||
                    BinaryPrimitives.ReadUInt16BigEndian(record[15..]) != 0 ||
                    BinaryPrimitives.ReadUInt16BigEndian(record[17..]) != 0 ||
                    BinaryPrimitives.ReadUInt16BigEndian(record[19..]) != 0)
                {
                    return false;
                }
                continue;
            }
            var item = new HouseFurnitureItem(
                checked((byte)slot),
                record[..HouseFurnitureItem.WirePrefixLength].ToArray(),
                record[12],
                templateId,
                BinaryPrimitives.ReadUInt16BigEndian(record[15..]),
                BinaryPrimitives.ReadUInt16BigEndian(record[17..]),
                BinaryPrimitives.ReadUInt16BigEndian(record[19..]));
            if (!IsLegalPlacement(item))
                return false;
            decoded.Add(item);
        }
        items = decoded.AsReadOnly();
        return true;
    }

    public static bool IsLegalPlacement(HouseFurnitureItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Orientation == HouseFurnitureItem.StoredOrientation ||
            item.Orientation <= 3 && (item.X != 0 || item.Z != 0);
    }

    private static byte[] BuildEditorDescriptor(
        ReadOnlySpan<byte> houseHeader,
        IReadOnlyList<HouseFurnitureItem> items)
    {
        if (houseHeader.Length != HouseHeaderLength)
        {
            throw new InvalidDataException(
                $"House storage header must contain {HouseHeaderLength} bytes.");
        }
        ArgumentNullException.ThrowIfNull(items);

        var rows = new HouseFurnitureItem?[FurnitureSlotCount];
        var highWater = 0;
        foreach (var item in items)
        {
            item.Validate();
            if (rows[item.Slot] is not null)
                throw new InvalidDataException($"Furniture slot {item.Slot} is duplicated.");
            rows[item.Slot] = item;
            highWater = Math.Max(highWater, item.Slot + 1);
        }

        var writer = new NetworkPacketWriter();

        // The editor cache preserves the House header's first four bytes, inserts its own fifth byte, then keeps the House header's three
        // big-endian words.
        writer.WriteBytes(houseHeader[..4]);
        writer.WriteByte(0);
        writer.WriteBytes(houseHeader[4..]);

        // The decoder reads this slot-array high-water mark, copies that many rows, then clears its remaining internal rows through slot
        // 254.
        writer.WriteByte(checked((byte)highWater));
        for (var slot = 0; slot < highWater; slot++)
        {
            var item = rows[slot];
            if (item is null)
            {
                writer.WriteBytes(new byte[FurnitureRecordLength]);
                continue;
            }

            writer.WriteBytes(item.WirePrefix);
            writer.WriteByte(item.Orientation);
            writer.WriteUInt16(item.TemplateId);
            writer.WriteUInt16(item.X);
            writer.WriteUInt16(item.Y);
            writer.WriteUInt16(item.Z);
        }
        writer.WriteByte(0); // Second storage-row family count

        var descriptor = writer.ToArray();
        var expectedLength = 13 + (highWater * FurnitureRecordLength);
        if (descriptor.Length != expectedLength)
        {
            throw new InvalidOperationException(
                $"Furniture editor descriptor has length {descriptor.Length}, " +
                $"expected {expectedLength}.");
        }
        return descriptor;
    }

    private static bool IsZero(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (value != 0)
                return false;
        }
        return true;
    }

    private static NetworkPacketWriter Begin(
        GameOpcode opcode,
        int sequence,
        int status)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(status);
        return writer;
    }

    private static byte[] RequireLength(NetworkPacketWriter writer, int expectedLength)
    {
        var packet = writer.ToArray();
        if (packet.Length != expectedLength)
            throw new InvalidOperationException("Furniture Storage response has an invalid wire length.");
        return packet;
    }
}
