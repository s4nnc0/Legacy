using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Battle Preparations in a Campaign front's room (application 9, mode 5, scene type 0x1A).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignPreparationTestingRule>))]
public enum CampaignPreparationTestingRule
{
    Off,

    /// <summary>In a described Campaign room.</summary>
    Panel,

    Carry,
}
