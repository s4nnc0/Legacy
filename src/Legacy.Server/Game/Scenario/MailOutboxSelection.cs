using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game.Scenario;

/// <summary>C2S 10 06 of the Desk's Outbox (task 158) and its answer under testing.progression retail.</summary>
internal static class MailOutboxSelection
{
    /// <summary>The request and its answer (class 0x10, type 0x06).</summary>
    internal const ushort Opcode = 0x1006;

    /// <summary>The request on the wire: opcode, sequence, u16, u8, u32, u32.</summary>
    internal const int RequestLength = 2 + 4 + 2 + 1 + 4 + 4;

    /// <summary>Answers a well-formed C2S 10 06 of an authenticated character under retail; otherwise returns false.</summary>
    internal static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ProgressionRules.Retail || packet.Length != RequestLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != Opcode ||
            session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(CityMainCommands.BuildResult(Opcode, sequence, CityMainCommands.UnableToProcess));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Desk Outbox: a sent post selected (10 06, sequence {sequence}) refused with 0x{CityMainCommands.UnableToProcess:X8}.");
        return true;
    }
}
