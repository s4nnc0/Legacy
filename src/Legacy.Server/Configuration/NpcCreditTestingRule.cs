using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Who is credited when an NPC of a team fells a player.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcCreditTestingRule>))]
public enum NpcCreditTestingRule
{
    /// <summary>Nobody: event 16 names the NPC's object; the fall is only the victim's withdrawal.</summary>
    None,

    /// <summary>
    /// The NPC's team: event 16 names the nearest player of the NPC's team (a player or a COM), whose commander K.O. it becomes; a neutral
    /// NPC credits nobody.
    /// </summary>
    Team,
}
