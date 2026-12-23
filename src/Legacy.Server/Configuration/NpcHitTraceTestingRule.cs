using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcHitTraceTestingRule>))]
public enum NpcHitTraceTestingRule
{
    /// <summary>Nothing is counted and no line is written.</summary>
    Off,

    On,
}
