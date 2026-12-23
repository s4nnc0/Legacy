using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What an exception thrown while the server serves a player does to that player and to the others.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FaultContainmentTestingRule>))]
public enum FaultContainmentTestingRule
{
    /// <summary>The exception leaves the read loop, the transport writes one WARN line and closes that connection.</summary>
    Off,

    /// <summary>
    /// At the packet boundary (<see cref="Transport.PacketFaults"/>; the match and its pumps keep their own faults under the same value).
    /// </summary>
    Contain,
}
