using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// C2S 04 08 and 04 0A of the Friends tasks 12 and 13 (Main Commands, Friends) and their answers under testing.progression retail.
/// </summary>
internal static class FriendsRequests
{
    /// <summary>Task 12's request (class 4, type 8).</summary>
    internal const ushort Remove = 0x0408;

    /// <summary>Task 13's request (class 4, type 0x0A).</summary>
    internal const ushort Change = 0x040A;

    /// <summary>The S2C whose listener answers task 12 (class 4, type 2).</summary>
    internal const ushort RemoveAnswer = 0x0402;

    /// <summary>04 08 on the wire: opcode, sequence, u32.</summary>
    internal const int RemoveLength = 2 + 4 + 4;

    /// <summary>04 0A on the wire: opcode, sequence, u32, u8.</summary>
    internal const int ChangeLength = 2 + 4 + 4 + 1;

    /// <summary>The S2C that answers <paramref name="opcode"/>, or 0 when it is not one of the two.</summary>
    internal static ushort AnswerOf(ushort opcode) => opcode switch
    {
        Remove => RemoveAnswer,
        Change => Change,
        _ => 0,
    };

    /// <summary>Answers a well-formed C2S 04 08 / 04 0A of an authenticated character under retail; otherwise returns false.</summary>
    internal static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ProgressionRules.Retail || packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (!(opcode == Remove && packet.Length == RemoveLength || opcode == Change && packet.Length == ChangeLength))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var answer = AnswerOf(opcode);
        result = GameProtocolResult.One(CityMainCommands.BuildResult(answer, sequence, CityMainCommands.UnableToProcess));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Friends: request 0x{opcode:X4} (sequence {sequence}) refused on 0x{answer:X4} with 0x{CityMainCommands.UnableToProcess:X8}.");
        return true;
    }
}
