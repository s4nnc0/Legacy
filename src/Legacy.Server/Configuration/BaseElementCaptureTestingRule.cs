using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a capture does to a base's element, the colour of its urns.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BaseElementCaptureTestingRule>))]
public enum BaseElementCaptureTestingRule
{
    /// <summary>The client's own rule.</summary>
    Orb,

    /// <summary>A base keeps the element it had at the start of the battle.</summary>
    Fixed,
}
