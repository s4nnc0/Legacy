using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The text after a player's name in the 03:0F identity (<see cref="Game.OriginSuffix"/>), the own reply and every peer's.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<OriginSuffixTestingRule>))]
public enum OriginSuffixTestingRule
{
    /// <summary>"name.DH" and the character's server id (at least 1), whatever the origin: every character shows DH1.</summary>
    Fixed,

    Origin,
}
