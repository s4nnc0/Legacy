using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Replies of the courtyard officials' and the office general's rows.</summary>
public static class CityCourtyardWireCodec
{
    public const ushort GuildSearchRequest = 0x0C26;
    public const ushort GuildNameRequest = 0x0C18;
    public const ushort GuildFormRequest = 0x0C01;
    public const ushort TrainingRoomRequest = 0x1903;
    public const ushort TrainingRoomReply = 0x1C02;

    public const byte VolunteerAlreadyServing = 3, VolunteerNotTrusted = 4, VolunteerConfirm = 6;

    /// <summary>Final 0C01 reply of Create Guild.</summary>
    public const int GuildPartyRequired = -1715;
    public const int GuildNameRejected = -1717;

    public const int GuildNameMaximum = 16;

    public sealed record BoardBonus(ushort ItemId, byte Pieces, string Name);

    public const byte BoardSize = 30;
    public const byte ItemKind = 6;
    public const int BoardRowsMaximum = 12;

    public static IReadOnlyList<BoardBonus> FirstBoard { get; } =
    [
        new(20, 5, "Tiger Amulet"), new(52, 10, "Large Flask"), new(58, 15, "Enchanted Mirror"),
        new(33, 20, "Hurricane Card"), new(21, 25, "Claw Amulet"), new(34, 30, "Seven Star Sash"),
    ];

    public static byte[] BuildVolunteer(int sequence, byte status)
    {
        var writer = Begin(GameOpcode.SceneTaskAction, sequence, CityNpcMenus.Volunteer);
        writer.WriteByte(status);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildIntroductions(int sequence)
    {
        var writer = Begin(GameOpcode.SceneTaskData, sequence, CityNpcMenus.Introduce);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildGuildSearch(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(GuildSearchRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    /// <summary>Sequence and result: 0C13, 0C18 and 0C01.</summary>
    public static byte[] BuildGuildResult(ushort opcode, int sequence, int result)
    {
        if (opcode is not (CityNpcMenus.CreateGuildRequest or GuildNameRequest or GuildFormRequest))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    public static byte[] BuildTraining(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(CityNpcMenus.TrainingRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildTrainingRoom(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(TrainingRoomReply);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildMusouBoard(int sequence, byte stamps, byte handedIn, byte officerCatalog,
        IReadOnlyList<BoardBonus> bonuses)
    {
        ArgumentNullException.ThrowIfNull(bonuses);
        if (bonuses.Count > BoardRowsMaximum || stamps > BoardSize || handedIn > bonuses.Count)
            throw new ArgumentOutOfRangeException(nameof(bonuses));
        var writer = Begin(GameOpcode.SceneTaskData, sequence, CityNpcMenus.SubmitMusouBoard);
        writer.WriteInt32(0);
        writer.WriteByte(stamps);
        writer.WriteByte(BoardSize);
        writer.WriteByte(handedIn);
        writer.WriteByte(officerCatalog);
        writer.WriteByte(0);
        writer.WriteByte((byte)bonuses.Count);
        foreach (var bonus in bonuses)
        {
            writer.WriteUInt16(bonus.ItemId);
            writer.WriteByte(bonus.Pieces);
            writer.WriteByte(ItemKind);
        }
        writer.WriteByte(1);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        return writer;
    }
}
