using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which hits light an NPC under <see cref="BurnTestingRule.Ticks"/> (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BurnPathsTestingRule>))]
public enum BurnPathsTestingRule
{
    /// <summary>Only a player's hit lights an NPC: an NPC's or a lieutenant's fire hit leaves a flame without Life.</summary>
    Off,

    /// <summary>With <c>burn</c> ticks, a fire hit of an NPC or of a lieutenant on an NPC lights it as a player's hit does.</summary>
    Hits,
}
