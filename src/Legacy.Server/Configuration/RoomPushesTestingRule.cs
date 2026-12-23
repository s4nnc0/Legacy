using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How an Arena, Melee or Mock Battle room tells its players about a change (<see cref="Game.ArenaProtocol"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomPushesTestingRule>))]
public enum RoomPushesTestingRule
{
    /// <summary>
    /// Every recipient's 6D03 and 6D04 are built when its turn comes, from the room as it is then, with the timer and the countdown message
    /// the caller chose when it decided.
    /// </summary>
    Loose,

    Serialized,
}
