using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game.Scenario;

/// <summary>C2S 10 07, 10 12, 10 13 and 10 14 of the Desk's Inbox and their answers under testing.progression retail.</summary>
internal static class MailInboxRequests
{
    /// <summary>Protect / unprotect a received post (class 0x10, type 0x07).</summary>
    internal const ushort Protect = 0x1007;

    /// <summary>The Inbox list's event 4 on the selected post (class 0x10, type 0x12).</summary>
    internal const ushort Receive = 0x1012;

    internal const ushort Follow = 0x1013;

    /// <summary>The request of the Inbox's state 0x22 (class 0x10, type 0x14).</summary>
    internal const ushort Close = 0x1014;

    /// <summary>10 07 on the wire: opcode, sequence, u16, u8, u32, u32, u8.</summary>
    internal const int ProtectLength = 2 + 4 + 2 + 1 + 4 + 4 + 1;

    /// <summary>10 12 / 10 13 / 10 14 on the wire: opcode, sequence, u16, u8, u32, u32.</summary>
    internal const int RequestLength = 2 + 4 + 2 + 1 + 4 + 4;

    /// <summary>The request length of <paramref name="opcode"/>, or 0 when it is not one of the four.</summary>
    internal static int LengthOf(ushort opcode) => opcode switch
    {
        Protect => ProtectLength,
        Receive or Follow or Close => RequestLength,
        _ => 0,
    };

    /// <summary>
    /// Answers a well-formed C2S 10 07 / 10 12 / 10 13 / 10 14 of an authenticated character under retail; otherwise returns false.
    /// </summary>
    internal static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ProgressionRules.Retail || packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var length = LengthOf(opcode);
        if (length == 0 || packet.Length != length)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(Refusal(opcode, sequence));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Desk Inbox: request 0x{opcode:X4} (sequence {sequence}) refused with 0x{CityMainCommands.UnableToProcess:X8}.");
        return true;
    }

    /// <summary>[opcode][sequence][0xFFFF1514], and for 10 12 the u8 its parser reads after the result.</summary>
    internal static byte[] Refusal(ushort opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(CityMainCommands.UnableToProcess);
        if (opcode == Receive)
            writer.WriteByte(0);
        return writer.ToArray();
    }
}
