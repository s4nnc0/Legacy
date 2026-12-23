using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ProgressionTestingRule>))]
public enum ProgressionTestingRule
{
    /// <summary>No progress record is read or written; every rule keeps its own behaviour.</summary>
    Off,

    Retail,
}
