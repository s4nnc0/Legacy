using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// The packets of the Communication Settings window (task 21), each in the shape of its parser and within the client's bounds.
/// </summary>
internal static class CommunicationSettingsWire
{
    public const ushort Open = 0x0322, Save = 0x0323;

    public const int BlockLength = 0x1BA, Marks = 0x1B1;

    /// <summary>The whole 0322: 2 + 4 + 4 + 4 + 4 + 2 + 442 + 433.</summary>
    public const int OpenLength = 895;

    /// <summary>The whole 0323 of the client: 2 + 4 + 4 + 2 + 442.</summary>
    public const int SaveLength = 454;

    public const int ContactOffset = 0x001, IntroductionOffset = 0x002, InviteMessageOffset = 0x0FF, FriendMessageOffset = 0x13C,
        FourthTextOffset = 0x179, GrandMasterOffset = 0x1B6, TimeZoneOffset = 0x1B7, WeaponOffset = 0x1B8;

    /// <summary>The places of the settings in a 0312 or 0313 reply.</summary>
    public const int RecordContact = 46, RecordAway = 47, RecordInvite = 48, RecordIntroduction = 153, RecordLength = 406;

    /// <summary>0322 [seq][0] with the block and the marks of the weapons the window offers.</summary>
    public static byte[] BuildOpen(int sequence, CommunicationValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Open);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(BlockLength);
        writer.WriteInt32(Marks);
        writer.WriteUInt16(BlockLength + Marks);
        writer.WriteBytes(BuildBlock(values));
        var marks = new byte[Marks];
        for (var weapon = 1; weapon < Marks; weapon++)
            marks[weapon] = CommunicationValues.Offers(weapon) ? (byte)1 : (byte)0;
        writer.WriteBytes(marks);
        return writer.ToArray();
    }

    /// <summary>The block of 442 bytes, from checked values only.</summary>
    public static byte[] BuildBlock(CommunicationValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        values = values.Checked();
        var block = new byte[BlockLength];
        block[0] = values.Flags;
        block[ContactOffset] = values.Contact;
        CommunicationText.Bytes(values.SelfIntroduction, CommunicationValues.IntroductionBytes, lines: true).CopyTo(block, IntroductionOffset);
        CommunicationText.Bytes(values.InviteMessage, CommunicationValues.MessageBytes).CopyTo(block, InviteMessageOffset);
        CommunicationText.Bytes(values.FriendMessage, CommunicationValues.MessageBytes).CopyTo(block, FriendMessageOffset);
        block[TimeZoneOffset] = values.TimeZone;
        BinaryPrimitives.WriteUInt16BigEndian(block.AsSpan(WeaponOffset), values.Weapon);
        return block;
    }

    /// <summary>The checked values of a 0323; false for any other length or for one whose two lengths are not the block's.</summary>
    public static bool TryReadSave(ReadOnlySpan<byte> packet, out CommunicationValues values)
    {
        values = CommunicationValues.Default;
        if (packet.Length != SaveLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != Save ||
            BinaryPrimitives.ReadInt32BigEndian(packet[6..]) != BlockLength || BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) != BlockLength)
            return false;
        var block = packet[12..];
        values = new CommunicationValues(block[0], block[ContactOffset], block[TimeZoneOffset], BinaryPrimitives.ReadUInt16BigEndian(block[WeaponOffset..]),
            CommunicationText.Read(block[IntroductionOffset..InviteMessageOffset], CommunicationValues.IntroductionBytes, lines: true),
            CommunicationText.Read(block[InviteMessageOffset..FriendMessageOffset], CommunicationValues.MessageBytes),
            CommunicationText.Read(block[FriendMessageOffset..FourthTextOffset], CommunicationValues.MessageBytes)).Checked();
        return true;
    }

    /// <summary>0323 [seq][0], the only result ever sent on this opcode.</summary>
    public static byte[] BuildSaved(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Save);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    /// <summary>Writes the settings into a 0312 or 0313 reply.</summary>
    public static void WriteRecord(byte[] reply, CommunicationValues values, bool own)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(values);
        if (reply.Length != RecordLength)
            throw new ArgumentOutOfRangeException(nameof(reply), "a record with an empty Online ID is 406 bytes with its header");
        values = values.Checked();
        reply[RecordContact] = own ? values.Contact : (byte)0;
        reply[RecordAway] = values.Away ? (byte)1 : (byte)0;
        reply[RecordInvite] = values.Invite ? (byte)1 : (byte)0;
        var text = reply.AsSpan(RecordIntroduction, CommunicationValues.IntroductionBytes + 1);
        text.Clear();
        CommunicationText.Bytes(values.SelfIntroduction, CommunicationValues.IntroductionBytes, lines: true).CopyTo(text);
    }
}
