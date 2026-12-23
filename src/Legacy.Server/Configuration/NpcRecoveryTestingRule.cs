using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How fast the NPCs recover in a base of their side.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcRecoveryTestingRule>))]
public enum NpcRecoveryTestingRule
{
    /// <summary>As the players: the base's element and a standing supply base multiply the rate (Wind ×2, ×3 in Elite).</summary>
    Element,

    /// <summary>
    /// The base rate alone (×1, a quarter per standing urn): the element's recovery is for the side's players only, not the NPCs.
    /// </summary>
    Plain,
}
