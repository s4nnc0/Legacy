using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcStatsTestingRule>))]
public enum NpcStatsTestingRule
{
    /// <summary>
    /// An NPC's or a lieutenant's hit takes a sixteenth of the player's Life maximum without the gear's Life, a player's hit on an NPC or a
    /// lieutenant 400 × power / 10.
    /// </summary>
    Off,

    /// <summary>With <c>damage: formula</c>.</summary>
    Retail,
}
