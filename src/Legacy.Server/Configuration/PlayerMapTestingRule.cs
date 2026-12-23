using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Where every client's overview map takes the other players' places for its shared vision (<see cref="Battle.ArenaMatch"/>,
/// ArenaMatch.PlayerMap.cs).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlayerMapTestingRule>))]
public enum PlayerMapTestingRule
{
    /// <summary>No event 9: every client keeps each other player's layout object at the start place its bootstrap gave it.</summary>
    Off,

    /// <summary>
    /// Event 9 with the place a player's own client reported, beside the relay of its movement, at most every 500 ms while it moves and 100
    /// ms apart when it stops.
    /// </summary>
    Shared,
}
