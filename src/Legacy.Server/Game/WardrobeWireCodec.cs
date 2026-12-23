using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public readonly record struct WardrobeRoster(byte[] Packet, ushort[][] Groups);

public static class WardrobeWireCodec
{
    public const ushort TaskId = 144;
    public const byte InteractionMode = 3;
    public const int PlayerEntityId = 0x00000100;
    public const int RosterPacketLength = 3_625;
    public const int ActionPacketLength = 3_621;

    private const int RecordLength = 8;
    private static readonly byte[] EmptyRecord = new byte[RecordLength];

    public static WardrobeRoster BuildRoster(
        int sequence,
        Character character,
        ClientGearCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(catalog);
        var equipped = EquipmentInWireOrder(character);
        var groups = catalog.BuildInventoryRows(character.Gender, equipped);
        var selectedRows = FindSelectedRows(groups, equipped);

        var writer = Begin(GameOpcode.SceneTaskData, sequence, 0);
        writer.WriteUInt16(TaskId);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(character.Gender);
        if (GearSlots.Active) writer.WriteInt32(GearSlots.Capacity); else
        writer.WriteInt32(0);
        WriteGroups(writer, groups, selectedRows);
        var packet = writer.ToArray();
        if (packet.Length != RosterPacketLength)
            throw new InvalidOperationException("The wardrobe roster has an invalid wire length.");
        return new WardrobeRoster(packet, groups);
    }

    public static byte[] BuildRosterFailure(int sequence)
        => BuildFailure(GameOpcode.SceneTaskData, sequence);

    public static byte[] BuildActionSuccess(int sequence, byte characterGender)
    {
        if (characterGender > (byte)ClientGearSex.Female)
            throw new ArgumentOutOfRangeException(nameof(characterGender));
        var writer = Begin(GameOpcode.SceneTaskAction, sequence, 0);
        writer.WriteUInt16(TaskId);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(characterGender);
        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
        {
            writer.WriteByte(0);
            writer.WriteBytes(new byte[ClientGearCatalog.RowsPerGroup * RecordLength]);
        }
        var packet = writer.ToArray();
        if (packet.Length != ActionPacketLength)
            throw new InvalidOperationException("The wardrobe action has an invalid wire length.");
        return packet;
    }

    public static byte[] BuildActionFailure(int sequence)
        => BuildFailure(GameOpcode.SceneTaskAction, sequence);

    public static byte[] BuildAppearanceInvalidation()
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.EntityAppearanceInvalidated);
        writer.WriteInt32(PlayerEntityId);
        return writer.ToArray();
    }

    public static ushort[] EquipmentInWireOrder(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return
        [
            character.HeadEquipmentId,
            character.TorsoEquipmentId,
            character.ArmsEquipmentId,
            character.LegsEquipmentId,
            character.CapeEquipmentId
        ];
    }

    private static byte[] FindSelectedRows(
        IReadOnlyList<ushort[]> groups,
        IReadOnlyList<ushort> equippedIds)
    {
        var rows = new byte[ClientGearCatalog.GroupCount];
        for (var group = 0; group < rows.Length; group++)
        {
            var equippedId = equippedIds[group];
            if (equippedId == 0)
                continue;
            var index = Array.IndexOf(groups[group], equippedId);
            if (index >= 0)
                rows[group] = checked((byte)(index + 1));
        }
        return rows;
    }

    private static void WriteGroups(
        NetworkPacketWriter writer,
        IReadOnlyList<ushort[]> groups,
        IReadOnlyList<byte> selectedRows)
    {
        if (groups.Count != ClientGearCatalog.GroupCount ||
            selectedRows.Count != ClientGearCatalog.GroupCount)
        {
            throw new ArgumentException("Wardrobe data requires five groups.");
        }

        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
        {
            var records = groups[group];
            if (records.Length > ClientGearCatalog.RowsPerGroup ||
                selectedRows[group] > records.Length)
            {
                throw new InvalidOperationException("A wardrobe group exceeds the client layout.");
            }
            writer.WriteByte(selectedRows[group]);
            for (var row = 0; row < ClientGearCatalog.RowsPerGroup; row++)
            {
                if (row >= records.Length)
                {
                    writer.WriteBytes(EmptyRecord);
                    continue;
                }
                writer.WriteUInt16(records[row]);
                writer.WriteByte(0);
                writer.WriteByte(0);
                writer.WriteByte(1);
                writer.WriteByte(0);
                writer.WriteByte(0);
                writer.WriteByte(0);
            }
        }
    }

    private static byte[] BuildFailure(GameOpcode opcode, int sequence)
    {
        var writer = Begin(opcode, sequence, -1);
        writer.WriteUInt16(TaskId);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
