using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What a Confront of two teams does when every player of one team has left after the launch (<see cref="Battle.ArenaMatch"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<EmptiedTeamTestingRule>))]
public enum EmptiedTeamTestingRule
{
    /// <summary>The emptied team's COMs keep it in the battle until the time limit.</summary>
    Wait,

    Forfeit,
}
