using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

/// <summary>The class-0x65 world reports of one Battle connection, counted by their event byte, under testing.progression retail.</summary>
public sealed class BattleEventTally
{
    private readonly int[] _received = new int[256];
    private readonly int[] _answered = new int[256];

    /// <summary>A tally for a new Battle connection under retail; null otherwise (nothing is counted).</summary>
    public static BattleEventTally? ForConnection() => ProgressionRules.Retail ? new BattleEventTally() : null;

    /// <summary>One C2S of the connection and the number of packets its answer had.</summary>
    public void Count(ReadOnlySpan<byte> packet, int answerPackets)
    {
        if (packet.Length < 2 || packet[0] != 0x65)
            return;
        _received[packet[1]]++;
        if (answerPackets > 0)
            _answered[packet[1]]++;
    }

    public int Received(byte eventByte) => _received[eventByte];

    public int Answered(byte eventByte) => _answered[eventByte];

    public string? Line(long clientId)
    {
        var parts = new List<string>();
        for (var index = 0; index < 256; index++)
            if (_received[index] > 0)
                parts.Add($"65{index:X2} received {_received[index]}, answered {_answered[index]}, unanswered {_received[index] - _answered[index]}");
        return parts.Count == 0 ? null : $"Battle[{clientId}] 0x65 world reports at the close: {string.Join("; ", parts)}.";
    }

    /// <summary>Writes <see cref="Line"/> once, if any report came.</summary>
    public void Log(long clientId)
    {
        if (Line(clientId) is { } line)
            ConsoleLog.Info(line);
    }
}
