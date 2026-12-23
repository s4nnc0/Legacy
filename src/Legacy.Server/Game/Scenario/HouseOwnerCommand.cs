using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game.Scenario;

/// <summary>C2S 14 08 of the client's command 195 in the character's own House, and its answer under testing.progression retail.</summary>
internal static class HouseOwnerCommand
{
    /// <summary>The request and its answer (class 0x14, type 0x08).</summary>
    internal const ushort Opcode = 0x1408;

    /// <summary>The only client command that sends 14 08.</summary>
    internal const ushort Command = 195;

    /// <summary>The request on the wire: opcode, sequence, command, the trailing 0.</summary>
    internal const int RequestLength = 2 + 4 + 2 + 4;

    /// <summary>The answer on the wire: opcode, sequence, result.</summary>
    internal const int AnswerLength = 2 + 4 + 4;

    /// <summary>The answer's result.</summary>
    internal const int Accepted = 1;

    /// <summary>Answers a well-formed C2S 14 08 of command 195 under retail; otherwise returns false and leaves the packet.</summary>
    internal static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ProgressionRules.Retail || packet.Length != RequestLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != Opcode ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != Command)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(BuildAnswer(sequence));
        // The answer ends command 195; the House introduction waits for the 6819 of its destroy (HouseIntroAfterTask195).
        HouseIntroAfterTask195.Answered(session);
        ConsoleLog.Info($"Game[{session.ConnectionId}] House command {Command} (14 08, sequence {sequence}) answered with result {Accepted}.");
        return true;
    }

    /// <summary>S2C 14 08: the request's sequence and result 1 (10 bytes).</summary>
    internal static byte[] BuildAnswer(int sequence)
    {
        var answer = new byte[AnswerLength];
        BinaryPrimitives.WriteUInt16BigEndian(answer, Opcode);
        BinaryPrimitives.WriteInt32BigEndian(answer.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(answer.AsSpan(6), Accepted);
        return answer;
    }
}
