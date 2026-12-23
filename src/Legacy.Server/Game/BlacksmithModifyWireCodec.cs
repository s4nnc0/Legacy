using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets and prices of the Blacksmith's Modify: Detailed Modification and Simple Modification.</summary>
public static class BlacksmithModifyWireCodec
{
    public const ushort DetailedTask = CityNpcMenus.DetailedModification;
    public const ushort SimpleTask = CityNpcMenus.SimpleModification;
    public const ushort DetailedResultOpcode = 0x0331;
    public const ushort SimpleResultOpcode = 0x0332;
    public const int ActionLength = 25;
    public const ushort ActionPayloadLength = 10;
    public const int ResultLength = 60;
    public const int SimpleFailureLength = 17;
    public const int DetailedFailureLength = 10;
    public const int EmptyListLength = 53;

    public const uint KindBasic = 0;
    public const uint KindIncrease = 1;
    public const uint KindEmblem = 2;
    public const uint KindMaxTemper = 3;

    /// <summary>Max Temper's one sub-list row.</summary>
    public const uint MaxTemperOption = 8;

    /// <summary>Emblem rows 4..9 set Emblem 6 to option − 4.</summary>
    public const uint FirstEmblem6Option = 4;

    public const uint LastEmblemOption = 9;

    public const byte Emblem1Flag = 1;

    public const byte Emblem6Flag = 2;

    public const int InsufficientGold = unchecked((int)0xFFFF08B8);

    public const int NotEnoughModifications = unchecked((int)0xFFFF08B2);

    public const int NotEnoughGems = unchecked((int)0xFFFF08B1);

    public const int InsufficientLegacyPoints = -2909;

    public const int UnableToProcess = CityMainCommands.UnableToProcess;

    private static readonly uint[] SimpleGold = [0, 500, 1000, 0, 1250, 2500, 0, 2500, 5000, 0, 5000, 10000, 0, 7500, 15000, 0, 10000, 20000];

    private static readonly uint[] DetailedLegacyPoints = [0, 35, 70, 0, 90, 180, 0, 180, 360, 0, 350, 700, 0, 500, 1000, 0, 700, 1400];

    public sealed record ModifyAction(int Sequence, ushort Task, byte Mode, int Target, byte Token, uint Kind, uint Option, byte OptionByte);

    /// <summary>The modification points a kind uses.</summary>
    public static int PointsOf(uint kind) => kind switch
    {
        KindBasic or KindMaxTemper => 1,
        KindIncrease or KindEmblem => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Of each of the five gems: Emblem 2, Max Temper 1.</summary>
    public static int GemsOfEach(uint kind) => kind switch
    {
        KindEmblem => 2,
        KindMaxTemper => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static uint SimplePrice(byte rank, int points, ushort b, uint c)
    {
        var table = SimpleGold[Index(rank, points)];
        var divisor = unchecked(300u + b + c);
        if (divisor == 0)
            throw new ArgumentOutOfRangeException(nameof(c), "300 + B + C is 0 in 32 bits: the client would divide by zero.");
        var numerator = (ulong)table * 300UL;
        return (uint)((numerator + divisor - 1) / divisor);
    }

    public static uint DetailedPrice(byte rank, int points) => DetailedLegacyPoints[Index(rank, points)];

    private static int Index(byte rank, int points)
    {
        if (rank > 5)
            throw new ArgumentOutOfRangeException(nameof(rank));
        if (points is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(points));
        return rank * 3 + points;
    }

    public static byte[] BuildList(int sequence, ushort task, long purse, ushort b, uint c, IReadOnlyList<ArmoryRosterEntry> rows,
        CharacterEconomy economy, byte gemFloor)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(economy);
        if (task is not (DetailedTask or SimpleTask))
            throw new ArgumentOutOfRangeException(nameof(task));
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "A Modify list holds at most 71 rows.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteUInt32(Wire(purse));
        writer.WriteInt32(rows.Count);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteUInt16(b);
        writer.WriteUInt32(c);
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(BlacksmithWireCodec.TokenFor(index), rows[index]));
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        foreach (var gem in BlacksmithWireCodec.Gems)
        {
            writer.WriteUInt16(gem);
            writer.WriteByte(Math.Max((byte)Math.Min(economy.QuantityOf(gem), byte.MaxValue), gemFloor));
        }
        return writer.ToArray();
    }

    public static bool TryParseAction(ReadOnlySpan<byte> packet, ushort task, out ModifyAction action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != task ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != ActionPayloadLength)
            return false;
        action = new ModifyAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), task, packet[8],
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15], BinaryPrimitives.ReadUInt32BigEndian(packet[16..]),
            BinaryPrimitives.ReadUInt32BigEndian(packet[20..]), packet[24]);
        return true;
    }

    public static byte[] BuildResult(ushort task, int sequence, ArmoryRosterEntry updated)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcodeOf(task));
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteBytes(new byte[7]);
        writer.WriteBytes(ArmoryWireCodec.BuildRecord(1, updated).AsSpan(1));
        return writer.ToArray();
    }

    public static byte[] BuildFailure(ushort task, int sequence, int code)
    {
        if (code >= 0)
            throw new ArgumentOutOfRangeException(nameof(code), "A Modify failure carries a negative code.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcodeOf(task));
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        if (task == SimpleTask)
            writer.WriteBytes(new byte[7]);
        return writer.ToArray();
    }

    public static byte[] BuildRefusal(ushort task, int sequence, int code) =>
        BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, code, task);

    public static ushort ResultOpcodeOf(ushort task) => task switch
    {
        SimpleTask => SimpleResultOpcode,
        DetailedTask => DetailedResultOpcode,
        _ => throw new ArgumentOutOfRangeException(nameof(task)),
    };

    /// <summary>A u32 of the panel: gold and Legacy Points are never negative and stay below 2^31.</summary>
    private static uint Wire(long value) => (uint)Math.Clamp(value, 0, int.MaxValue);
}
