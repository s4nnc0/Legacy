using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What the Game server writes for a request no handler knows while <c>LieutenantHouse.SwallowUnknown</c> leaves it unanswered
/// (<see cref="Diagnostics.PacketLog"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<UnknownOpcodesTestingRule>))]
public enum UnknownOpcodesTestingRule
{
    /// <summary>
    /// Unanswered at any time, before the login too, and one raw "[trace] swallowed" console line with the whole body in hex (up to 60 KiB)
    /// for every such packet.
    /// </summary>
    ProbeLog,

    /// <summary>Before the Game login the connection closes (as for an unsupported opcode).</summary>
    Bounded,
}
