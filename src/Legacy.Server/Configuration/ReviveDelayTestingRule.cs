using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How long a felled player waits before it comes back.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviveDelayTestingRule>))]
public enum ReviveDelayTestingRule
{
    /// <summary>5 s after the fall.</summary>
    Server,

    /// <summary>4 s, the client's own gate.</summary>
    Client,

    Instant,
}
