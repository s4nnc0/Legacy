using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Small town service fixes (<see cref="Game.TownFixes"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TownFixesTestingRule>))]
public enum TownFixesTestingRule
{
    None,

    /// <summary>The Marshal's Quest row opens the same Quest panel (0A0B, no quests taken) as the other NPCs' rows.</summary>
    MarshalQuest,
}
