using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TemperFillTestingRule>))]
public enum TemperFillTestingRule
{
    /// <summary>A partly tempered copy carries its saved levels only (an untempered copy gets the spread).</summary>
    Off,

    Capacity,
}
