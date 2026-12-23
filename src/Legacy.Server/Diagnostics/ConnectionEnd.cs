using System.Diagnostics;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

public sealed class ConnectionEnd
{
    private readonly string _channel;
    private readonly long _clientId;
    private int _packets;
    private ushort _last;
    private long _lastAt;
    private string? _fault;

    private ConnectionEnd(string channel, long clientId)
    {
        _channel = channel;
        _clientId = clientId;
    }

    /// <summary>A tracker for a new connection under retail; null otherwise (nothing is tracked or written).</summary>
    public static ConnectionEnd? For(string channel, long clientId) =>
        ProgressionRules.Retail ? new ConnectionEnd(channel, clientId) : null;

    /// <summary>One C2S packet handed to the processor.</summary>
    public void Packet(ushort opcode)
    {
        _packets++;
        _last = opcode;
        _lastAt = Stopwatch.GetTimestamp();
    }

    /// <summary>An exception filter: records the first exception's type and never catches it (always false).</summary>
    public bool Fault(Exception exception)
    {
        if (exception is not OperationCanceledException)
            _fault ??= exception.GetType().Name;
        return false;
    }

    /// <summary>The line for a connection whose own cancellation was <paramref name="retired"/> at its end.</summary>
    public string Line(bool retired)
    {
        var how = _fault is not null ? $"fault {_fault}" : retired ? "retired" : "peer";
        var last = _packets == 0
            ? "no C2S"
            : $"last C2S 0x{_last:X4} {Stopwatch.GetElapsedTime(_lastAt).TotalSeconds:0.0} s before";
        return $"{_channel}[{_clientId}] connection closed ({how}): {_packets} C2S processed, {last}.";
    }

    /// <summary>Writes <see cref="Line"/> once.</summary>
    public void Close(bool retired) => ConsoleLog.Info(Line(retired));
}
