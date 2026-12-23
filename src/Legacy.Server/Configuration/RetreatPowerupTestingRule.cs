using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<RetreatPowerupTestingRule>))]
public enum RetreatPowerupTestingRule
{
    /// <summary>Every Mock and Melee room carries Remain, whatever its creator asked.</summary>
    Remain,

    /// <summary>The creator's value 0..2.</summary>
    Room,

    Enhanced,
}
