using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How long a finished Campaign battle's pending Results wait for the character's Results login (<see cref="Battle.Split.PveRules"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignResultsTestingRule>))]
public enum CampaignResultsTestingRule
{
    /// <summary>One pending result per character, the latest of either kind wins, none expires.</summary>
    Latest,

    /// <summary>A pending result lives with its Results return.</summary>
    BoundToReturn,
}
