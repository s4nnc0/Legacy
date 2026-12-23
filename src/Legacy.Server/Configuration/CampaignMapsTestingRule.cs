using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The terrain of a Campaign battle (<see cref="Game.CampaignMaps"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignMapsTestingRule>))]
public enum CampaignMapsTestingRule
{
    /// <summary>One map for each battlefield (Marsh, River Port, Plains).</summary>
    Fixed,

    /// <summary>One map of the battlefield's pool, drawn once for each room; the room shows "?" for it.</summary>
    Pool,
}
