using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>A Campaign selection (1701) by a character whose Force has no side in that Campaign's War Council.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignSpectatorsTestingRule>))]
public enum CampaignSpectatorsTestingRule
{
    /// <summary>
    /// Every row of the Campaign list can be selected; a character of neither side enters the War Council, where the client has no side for
    /// it (side 2).
    /// </summary>
    Admit,

    Refuse,
}
