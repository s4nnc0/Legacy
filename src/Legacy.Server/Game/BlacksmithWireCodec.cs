using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The Blacksmith's packets.</summary>
public static class BlacksmithWireCodec
{
    public const ushort TemperTask = 105;
    public const ushort MaxTemperTask = 456;
    public const int UnableToProcess = CityMainCommands.UnableToProcess;
    public const int InsufficientGold = unchecked((int)0xFFFF052F);
    public const int TemperActionLength = 20;
    public const int TemperResultLength = 71;

    /// <summary>The gem ids in the order of the list's gem block; the client matches them by id.</summary>
    public static readonly ushort[] Gems = [5, 4, 2, 3, 1];

    /// <summary>The chi jewels of Max Temper: Rain Drop, Lapis Lazuli Stone, Pointed Crystal.</summary>
    public static readonly ushort[] Jewels = [595, 596, 597];

    public sealed record TemperAction(int Sequence, ushort Task, byte Mode, int Target, byte Token, ushort Stat, ushort Material);

    public static byte[] BuildTemperList(int sequence, ushort task, long gold, byte status, IReadOnlyList<ArmoryRosterEntry> rows,
        CharacterEconomy economy)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(economy);
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "A Temper list holds at most 71 records.");
        if (status > 20)
            throw new ArgumentOutOfRangeException(nameof(status));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt32(checked((uint)Math.Clamp(gold, 0, uint.MaxValue)));
        writer.WriteByte(status);
        writer.WriteInt32(rows.Count);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteUInt16(0);
        writer.WriteUInt32(0);
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(TokenFor(index), rows[index]));
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        foreach (var gem in Gems)
        {
            writer.WriteUInt16(gem);
            writer.WriteByte(checked((byte)Math.Min(economy.QuantityOf(gem), byte.MaxValue)));
        }
        foreach (var jewel in Jewels)
        {
            writer.WriteUInt16(jewel);
            writer.WriteByte(checked((byte)Math.Min(economy.QuantityOf(jewel), byte.MaxValue)));
        }
        return writer.ToArray();
    }

    public static bool TryParseTemperAction(ReadOnlySpan<byte> packet, out TemperAction action)
    {
        action = null!;
        if (packet.Length < TemperActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != 5)
            return false;
        action = new TemperAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), BinaryPrimitives.ReadUInt16BigEndian(packet[6..]),
            packet[8], BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], BinaryPrimitives.ReadUInt16BigEndian(packet[16..]),
            BinaryPrimitives.ReadUInt16BigEndian(packet[18..]));
        return true;
    }

    public static byte[] BuildTemperResult(int sequence, ushort task, long goldAfter, ArmoryRosterEntry updated, ushort stat,
        bool special, bool speedSpecial = false)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteByte(1);
        writer.WriteUInt32(checked((uint)Math.Clamp(goldAfter, 0, uint.MaxValue)));
        writer.WriteBytes(new byte[7]);
        writer.WriteBytes(ArmoryWireCodec.BuildRecord(1, updated).AsSpan(1));
        writer.WriteUInt16(stat);
        writer.WriteByte(special ? (byte)1 : (byte)0);
        writer.WriteByte(speedSpecial ? (byte)1 : (byte)0);
        return writer.ToArray();
    }

    public static byte[] BuildRefusal(GameOpcode opcode, int sequence, int code, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }

    /// <summary>Row tokens 1..71, skipping 0x48 (the list terminator); 0 and 0xFF are never issued.</summary>
    public static byte TokenFor(int index)
    {
        if (index < 0 || index >= ClientWeaponCatalog.ArmoryWireCapacity - 1)
            throw new ArgumentOutOfRangeException(nameof(index));
        var ordinal = checked((byte)(index + 1));
        return ordinal >= ArmoryWireCodec.EndMarker ? checked((byte)(ordinal + 1)) : ordinal;
    }
}
