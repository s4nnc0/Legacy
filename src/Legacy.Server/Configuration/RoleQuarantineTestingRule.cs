using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<RoleQuarantineTestingRule>))]
public enum RoleQuarantineTestingRule
{
    /// <summary>2 s, the Campaign battle's quarantine.</summary>
    TwoSeconds,

    FiveSeconds,

    FifteenSeconds,
}
