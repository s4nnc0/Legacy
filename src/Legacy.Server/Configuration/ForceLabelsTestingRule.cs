using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ForceLabelsTestingRule>))]
public enum ForceLabelsTestingRule
{
    /// <summary>One world of scenario 10 (key 1).</summary>
    Rulers,

    /// <summary>Two worlds with the key 1.</summary>
    Kingdoms,
}
