using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the server measures its own runtime (<see cref="Diagnostics.RuntimeProbe"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RuntimeProbeTestingRule>))]
public enum RuntimeProbeTestingRule
{
    /// <summary>Nothing is started: no thread, no event listener, no socket, no line.</summary>
    Off,

    /// <summary>One dedicated thread times two hops every 50 ms.</summary>
    Log,
}
