using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game.Scenario;

/// <summary>C2S 03 2F of the Bed's Reincarnate row in the character's own House, and its answer under testing.progression retail.</summary>
internal static class HouseBedReincarnate
{
    /// <summary>The request and its answer (class 0x03, type 0x2F).</summary>
    internal const ushort Opcode = 0x032F;

    /// <summary>The Bed menu's row that sends 03 2F (task 74, Reincarnate).</summary>
    internal const ushort Task = 74;

    /// <summary>The request on the wire: opcode, sequence, the task.</summary>
    internal const int RequestLength = 2 + 4 + 2;

    /// <summary>The answer on the wire: opcode, sequence, result.</summary>
    internal const int AnswerLength = 2 + 4 + 4;

    /// <summary>Answers a well-formed C2S 03 2F under retail (every argument); otherwise returns false.</summary>
    internal static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ProgressionRules.Retail || packet.Length != RequestLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != Opcode)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(CityMainCommands.BuildResult(Opcode, sequence, CityMainCommands.UnableToProcess));
        ConsoleLog.Info($"Game[{session.ConnectionId}] House Bed: row {BinaryPrimitives.ReadUInt16BigEndian(packet[6..])} (03 2F, sequence {sequence}) refused with 0x{CityMainCommands.UnableToProcess:X8}.");
        return true;
    }
}
