using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Battle Preparations in the room.</summary>
public static partial class ArenaWireCodec
{
    public const ushort LieutenantsTask = 7;
    public const ushort PreparationItemsTask = 6;
    public const byte PreparationMode = 4;
    public const int PreparationRequestLength = 29;
    public const ushort PreparationFieldsLength = 16;
    public const byte NoLieutenant = 0xFF;
    public const int PreparationItemSlots = 110;

    public const int RowWeaponOffset = 55, RowSpecialItemOffset = 65, RowSupportItemOffset = 67;

    /// <summary>The own row's lieutenant index, read back by the panel.</summary>
    public const int RowLieutenantOffset = 110;

    /// <summary>The Battle Preparations choice in a row: the weapon for every viewer, the items in the recipient's own row.</summary>
    private static void WritePick(byte[] row, RoomPlayer player)
    {
        if (player.Pick is not { } pick)
            return;
        if (pick.HasWeapon)
            BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(RowWeaponOffset), pick.WeaponCatalogId);
        if (!player.Recipient)
            return;
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(RowSpecialItemOffset), pick.SpecialItemId);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(RowSupportItemOffset), pick.SupportItemId);
        row[RowLieutenantOffset] = pick.Lieutenant;
    }

    /// <summary>080F / 080C: result 0, the room handle and the recipient's whole team.</summary>
    public static byte[] BuildTeamLoadout(GameOpcode opcode, int sequence, int roomId, IReadOnlyList<RoomPlayer> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (opcode is not (GameOpcode.QuestRoomLoadout or GameOpcode.QuestRoomPreparation))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var recipient = players.SingleOrDefault(player => player.Recipient)
            ?? throw new ArgumentException("The team block needs the recipient's own row.", nameof(players));
        var blob = new byte[CampaignRoomWireCodec.LoadoutLength];
        var slots = new bool[TeamCapacity];
        foreach (var player in players)
        {
            if (player.Team != recipient.Team)
                continue;
            if (player.Slot is < 0 or >= TeamCapacity || slots[player.Slot])
                throw new ArgumentOutOfRangeException(nameof(players));
            slots[player.Slot] = true;
            BuildPlayer(player).CopyTo(blob, LoadoutRowsOffset + player.Slot * CampaignRoomWireCodec.PlayerRowLength);
        }
        var writer = Begin((ushort)opcode, sequence, 0);
        writer.WriteInt32(roomId);
        writer.WriteUInt16((ushort)blob.Length);
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    /// <summary>The first row of the team block.</summary>
    public const int LoadoutRowsOffset = 54;

    /// <summary>080C refused: u32 sequence, result −1, the handle; the sink leaves the room model as it was.</summary>
    public static byte[] BuildPreparationRefusal(int sequence, int handle)
    {
        var writer = Begin((ushort)GameOpcode.QuestRoomPreparation, sequence, -1);
        writer.WriteInt32(handle);
        return writer.ToArray();
    }

    /// <summary>0A0B task 7 with no lieutenant: count 0 and both marks 0xFF (no record index matches them).</summary>
    public static byte[] BuildPreparationLieutenants(int sequence)
    {
        var writer = Begin((ushort)GameOpcode.SceneTaskData, sequence, 0);
        writer.WriteUInt16(LieutenantsTask);
        writer.WriteByte(0);
        writer.WriteByte(NoLieutenant);
        writer.WriteByte(NoLieutenant);
        return writer.ToArray();
    }
}
