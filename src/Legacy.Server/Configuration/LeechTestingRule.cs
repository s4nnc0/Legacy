using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<LeechTestingRule>))]
public enum LeechTestingRule
{
    /// <summary>A fifth of the Life the hit took in the server's scale (an NPC leader 600, an officer 1600).</summary>
    Fifth,

    /// <summary>
    /// A tenth of the Life the hit took as the clients are shown it (event 37: an NPC's <c>ShownLife</c>, a player's own Life), at least 1;
    /// nothing while the user's Musou runs.
    /// </summary>
    Shown,

    /// <summary>
    /// Two hundredths of the Life the hit took as the clients are shown it (event 37), the fractions kept per user for its next hit, no "at
    /// least 1"
    /// </summary>
    Retail,
}
