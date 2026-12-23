using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Forces the War Council and a Campaign front's room carry to the client.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignForcesTestingRule>))]
public enum CampaignForcesTestingRule
{
    World,

    /// <summary>
    /// 1704 names the leading Force of each side as the client's camp (13 as 1; 1, 2 and 3 as they are) and the room's 080B carries its two
    /// Forces and its Force lists as camps.
    /// </summary>
    Camp,
}
