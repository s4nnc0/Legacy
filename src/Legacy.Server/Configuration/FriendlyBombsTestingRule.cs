using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the bomb of Iron Rod's Jump Charge hurts a teammate (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FriendlyBombsTestingRule>))]
public enum FriendlyBombsTestingRule
{
    Off,

    /// <summary>
    /// The report of attack 214 that the struck player's own client sends for a teammate's bomb lowers its Life by the damage the same hit
    /// takes from an enemy, never below 1 Life.
    /// </summary>
    JumpCharge,
}
