using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the Blacksmith's Repair.</summary>
public static class BlacksmithRepairWireCodec
{
    public const ushort RepairTemperTask = CityNpcMenus.RepairTemper;
    public const ushort ElementalRepairTask = CityNpcMenus.ElementalRepair;
    public const ushort MaxTemperRepairTask = CityNpcMenus.MaxTemperRepair;
    public const ushort ResultOpcode = 0x0333;
    public const int ActionLength = 20;
    public const ushort ActionPayloadLength = 5;
    public const int ResultLength = 19;
    public const int FailureLength = 10;
    public const int EmptyGemListLength = 52;
    public const int EmptyOreListLength = 31;
    public const int RowLength = ArmoryWireCodec.RecordLength + 4;

    /// <summary>Ore, the item of Elemental Repair.</summary>
    public const ushort Ore = 174;

    public const int NoNeedToRepair = unchecked((int)0xFFFF08B0);

    public const int InsufficientGold = unchecked((int)0xFFFF08B8);

    public const int NotEnoughGems = unchecked((int)0xFFFF08B1);

    public const int UnableToProcess = CityMainCommands.UnableToProcess;

    public sealed record RepairRow(ArmoryRosterEntry Entry, long Price);

    public sealed record RepairAction(int Sequence, ushort Task, byte Mode, int Target, byte Token, ushort Item, ushort Extra);

    /// <summary>The three rows of the Repair submenu.</summary>
    public static bool IsRepairTask(ushort task) => task is RepairTemperTask or ElementalRepairTask or MaxTemperRepairTask;

    public static byte[] BuildList(int sequence, ushort task, long gold, IReadOnlyList<RepairRow> rows, CharacterEconomy economy,
        byte heldFloor)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(economy);
        if (!IsRepairTask(task))
            throw new ArgumentOutOfRangeException(nameof(task));
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "A Repair list holds at most 71 rows.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteUInt32(Wire(gold));
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
        {
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(BlacksmithWireCodec.TokenFor(index), rows[index].Entry));
            writer.WriteUInt32(Wire(rows[index].Price));
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        if (task == ElementalRepairTask)
        {
            writer.WriteUInt16(Ore);
            if (OreSupply.Infinite) writer.WriteByte(OreSupply.Held); else
            writer.WriteByte(Held(economy, Ore, heldFloor));
            return writer.ToArray();
        }
        foreach (var gem in BlacksmithWireCodec.Gems)
        {
            writer.WriteUInt16(gem);
            writer.WriteByte(Held(economy, gem, heldFloor));
        }
        foreach (var jewel in BlacksmithWireCodec.Jewels)
        {
            writer.WriteUInt16(jewel);
            writer.WriteByte(Held(economy, jewel, 0));
        }
        return writer.ToArray();
    }

    public static bool TryParseAction(ReadOnlySpan<byte> packet, ushort task, out RepairAction action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != task ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionPayloadLength)
            return false;
        action = new RepairAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), task, packet[8],
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], BinaryPrimitives.ReadUInt16BigEndian(packet[16..]),
            BinaryPrimitives.ReadUInt16BigEndian(packet[18..]));
        return true;
    }

    public static byte[] BuildResult(int sequence, int countUsed, long goldUsed, bool speedSpecial = false)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(checked((byte)countUsed));
        writer.WriteUInt32(Wire(goldUsed));
        writer.WriteByte(speedSpecial ? (byte)1 : (byte)0);
        return writer.ToArray();
    }

    public static byte[] BuildFailure(int sequence, int code)
    {
        if (code >= 0)
            throw new ArgumentOutOfRangeException(nameof(code), "A 0x0333 failure carries a negative code.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        return writer.ToArray();
    }

    public static byte[] BuildRefusal(ushort task, int sequence, int code) =>
        BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, code, task);

    private static byte Held(CharacterEconomy economy, ushort item, byte floor) =>
        Math.Max((byte)Math.Min(economy.QuantityOf(item), byte.MaxValue), floor);

    /// <summary>A u32 of the panel: gold and prices are never negative and stay below 2^31.</summary>
    private static uint Wire(long value) => (uint)Math.Clamp(value, 0, int.MaxValue);
}
