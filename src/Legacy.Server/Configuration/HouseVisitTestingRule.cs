using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The visit of a friend's House (<see cref="Game.HouseVisit"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HouseVisitTestingRule>))]
public enum HouseVisitTestingRule
{
    /// <summary>No visit: the second click on a Quarters door gets the completion 0A10.</summary>
    Off,

    /// <summary>The visit as <see cref="Game.HouseVisit"/> serves it.</summary>
    Retail,
}
