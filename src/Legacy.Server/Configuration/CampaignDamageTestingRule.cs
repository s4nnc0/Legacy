using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The damage of the hits in a Campaign battle (<see cref="Battle.CampaignDamage"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CampaignDamageTestingRule>))]
public enum CampaignDamageTestingRule
{
    /// <summary>400 for a hit of the player and 120 for a hit of an NPC, whatever the weapon and the troop.</summary>
    Flat,

    /// <summary>
    /// The player's Attack against a troop's Defense and a troop's Attack against the player's Defense, times the power of the move.
    /// </summary>
    Retail,
}
