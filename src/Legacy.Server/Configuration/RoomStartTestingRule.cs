using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// When an Arena, Melee or Mock Battle room starts its countdown (<see cref="Game.ArenaRoomRegistry.TryBeginCountdown"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomStartTestingRule>))]
public enum RoomStartTestingRule
{
    /// <summary>
    /// At least one player in each team, every player in the room scene (080B) and ready: a player alone, or a team alone, never starts.
    /// </summary>
    BothTeams,

    /// <summary>At least one player, every player in the room scene (080B) and ready: a room starts with one team.</summary>
    AnyTeam,
}
