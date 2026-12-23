using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where console log lines go (<see cref="Diagnostics.QueuedConsoleSink"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogSinkTestingRule>))]
public enum LogSinkTestingRule
{
    /// <summary>Straight to the console.</summary>
    Console,

    /// <summary>Into a bounded in-memory queue that one dedicated thread writes out; a line costs microseconds under the lock.</summary>
    Queued,
}

[JsonConverter(typeof(JsonStringEnumConverter<PacketLogTestingRule>))]
public enum PacketLogTestingRule
{
    /// <summary>Every answered class-0x65 world report and every other packet.</summary>
    All,

    /// <summary>No line for class-0x65 world reports (heartbeats and their S2C 38); every other packet is still logged.</summary>
    Quiet,
}

/// <summary>How a Battle connection's queued packets are written (<see cref="Transport.BattleWrites"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleWritesTestingRule>))]
public enum BattleWritesTestingRule
{
    /// <summary>One socket write per packet.</summary>
    PerPacket,

    /// <summary>
    /// Everything already queued for the connection is encrypted in order and written with one socket write, so a hit's Life and the
    /// relayed motion arrive in one segment.
    /// </summary>
    Coalesced,
}
