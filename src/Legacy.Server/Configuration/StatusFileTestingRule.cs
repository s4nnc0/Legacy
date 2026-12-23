using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Whether the server keeps a small status file (<see cref="Runtime.StatusFile"/>) for an outside tool to read before a restart.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<StatusFileTestingRule>))]
public enum StatusFileTestingRule
{
    /// <summary>Nothing is written; no thread, no line.</summary>
    Off,

    Write,
}
