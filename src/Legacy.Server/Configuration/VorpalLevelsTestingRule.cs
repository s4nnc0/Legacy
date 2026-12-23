using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How the level of a vorpal hit is counted; the minimum stays 15 + 5 × level (<see cref="VorpalTestingRule"/>,
/// <see cref="VorpalDamageTestingRule"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<VorpalLevelsTestingRule>))]
public enum VorpalLevelsTestingRule
{
    /// <summary>The level of the one source that gave the hit its vorpal.</summary>
    Orb,

    /// <summary>
    /// The levels add up as for the other elements: the vorpal orb's 1 or 2, one for the attacker's own vorpal base with an urn standing,
    /// one for Stream, one for a vorpal weapon.
    /// </summary>
    Sum,
}
