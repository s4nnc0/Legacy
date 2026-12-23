using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The worn gear's element resistance in a Campaign battle (<see cref="Battle.CampaignGearResist"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignGearResistTestingRule>))]
public enum CampaignGearResistTestingRule
{
    /// <summary>The Campaign record carries no gear resistance: wire 57..71 = 0.</summary>
    Off,

    On,
}
