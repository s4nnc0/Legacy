using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Login;

/// <summary>C2S 7F 01 on the Login connection under testing.progression retail.</summary>
public static class LoginCrashReport
{
    public const ushort Opcode = 0x7F01;

    private const int MaximumTextBytes = 8_189;
    private const int MaximumLineCharacters = 512;

    /// <summary>Logs a well-formed 7F 01 under retail and returns true (no answer is due); otherwise false.</summary>
    public static bool TryLog(LoginSessionContext session, ReadOnlySpan<byte> packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ProgressionRules.Retail || packet.Length < 4 || packet.Length > 3 + MaximumTextBytes ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != Opcode)
            return false;
        var kind = packet[2];
        var text = Encoding.UTF8.GetString(packet[3..]).TrimEnd('\0');
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = lines.Length == 0 ? "<empty>" : Bound(lines[0]);
        var fault = lines.FirstOrDefault(line => line.Contains("Eip=0x", StringComparison.OrdinalIgnoreCase)) is { } eip
            ? Bound(eip)
            : "<not present in this chunk>";
        ConsoleLog.Warning($"Login[{session.ConnectionId}] client {(kind == 3 ? "crash" : "diagnostic")} report on the Login connection " +
            $"(Kind: 0x{kind:X2}, Bytes: {packet.Length - 3}, Summary: {summary}, FaultContext: {fault}); no answer.");
        return true;
    }

    private static string Bound(string line)
    {
        var bounded = line.AsSpan(0, Math.Min(line.Length, MaximumLineCharacters));
        var result = new StringBuilder(bounded.Length);
        foreach (var character in bounded)
            result.Append(char.IsControl(character) ? ' ' : character);
        return result.ToString();
    }
}
