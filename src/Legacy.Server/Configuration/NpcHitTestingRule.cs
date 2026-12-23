using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcHitTestingRule>))]
public enum NpcHitTestingRule
{
    /// <summary>A sixteenth of the player's Life maximum without the gear's Life, from every NPC.</summary>
    Sixteenth,

    Retail,
}
