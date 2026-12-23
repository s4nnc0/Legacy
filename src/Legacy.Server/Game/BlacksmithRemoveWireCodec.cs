using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The packets of the Blacksmith's Remove Tempering.</summary>
public static class BlacksmithRemoveWireCodec
{
    public const ushort RemoveTask = CityNpcMenus.RemoveTempering;
    public const ushort ResultOpcode = 0x0334;
    public const int ActionLength = 16;
    public const int ResultLength = 65;
    public const int FailureLength = 10;
    public const int EmptyListLength = 32;
    public const int RowLength = ArmoryWireCodec.RecordLength + 4;

    public const int NoTempering = unchecked((int)0xFFFF08AF);

    public const int InsufficientLegacyPoints = -2909;

    public const int UnableToProcess = CityMainCommands.UnableToProcess;

    public sealed record RemoveRow(ArmoryRosterEntry Entry, long Cost);

    public sealed record RemoveAction(int Sequence, ushort Task, byte Mode, int Target, byte Token);

    public static byte[] BuildList(int sequence, long legacyPoints, IReadOnlyList<RemoveRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "A Remove Tempering list holds at most 71 rows.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(RemoveTask);
        writer.WriteUInt32(Wire(legacyPoints));
        writer.WriteInt32(rows.Count);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
        {
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(BlacksmithWireCodec.TokenFor(index), rows[index].Entry));
            writer.WriteUInt32(Wire(rows[index].Cost));
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return writer.ToArray();
    }

    public static bool TryParseAction(ReadOnlySpan<byte> packet, out RemoveAction action)
    {
        action = null!;
        if (packet.Length != ActionLength ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != RemoveTask ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != 1)
            return false;
        action = new RemoveAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), RemoveTask, packet[8],
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15]);
        return true;
    }

    public static byte[] BuildResult(int sequence, long legacyPointsUsed, ArmoryRosterEntry updated)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteUInt32(Wire(legacyPointsUsed));
        writer.WriteBytes(new byte[7]);
        writer.WriteBytes(ArmoryWireCodec.BuildRecord(1, updated).AsSpan(1));
        return writer.ToArray();
    }

    public static byte[] BuildFailure(int sequence, int code)
    {
        if (code >= 0)
            throw new ArgumentOutOfRangeException(nameof(code), "A 0x0334 failure carries a negative code.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        return writer.ToArray();
    }

    public static byte[] BuildRefusal(int sequence, int code) =>
        BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, code, RemoveTask);

    /// <summary>A u32 of the panel: Legacy Points and costs are never negative and stay below 2^31.</summary>
    private static uint Wire(long value) => (uint)Math.Clamp(value, 0, int.MaxValue);
}
