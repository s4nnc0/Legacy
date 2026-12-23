using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Who owns the fill-in AI officers of a battle launched with one team (testing.roomStart anyTeam, testing.fillIns driven).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FillInDriversTestingRule>))]
public enum FillInDriversTestingRule
{
    /// <summary>
    /// A place is owned by a player of its own team (<see cref="Battle.FillInOfficers.DriverOf"/>); the places of a team with no player
    /// have no owner, stand, and no client reports a hit on them.
    /// </summary>
    Team,

    EmptyTeam,
}
