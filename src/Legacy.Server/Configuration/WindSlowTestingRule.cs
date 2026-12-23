using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a wind hit slows the struck player.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WindSlowTestingRule>))]
public enum WindSlowTestingRule
{
    /// <summary>No event 58 is sent and event 39 never carries 0x800.</summary>
    Off,

    Players,

    OwnBase,
}
