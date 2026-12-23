using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<HitAuditTestingRule>))]
public enum HitAuditTestingRule
{
    /// <summary>Nothing is counted and no line is written.</summary>
    Off,

    /// <summary>Per battle, under the match lock, counters only, by the attacking seat.</summary>
    Summary,
}
