using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How the room list requests (0807 ids, 0809 pages, the Melee 1201 rows, the Arena 1C02 counts) and the room scene's member lookup read
/// the room registry (<see cref="Game.ArenaRoomRegistry"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomPagesTestingRule>))]
public enum RoomPagesTestingRule
{
    /// <summary>
    /// Every read prunes closed connections under the registry lock, asking the scene presence (its own lock) once per member.
    /// </summary>
    Legacy,

    /// <summary>
    /// One prune per request, with the connection checks outside the registry lock; the page's rooms are taken under one lock.
    /// </summary>
    Indexed,
}
