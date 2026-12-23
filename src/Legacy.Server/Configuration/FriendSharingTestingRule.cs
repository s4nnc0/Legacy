using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Sharing and View of the Friend List (<see cref="Game.FriendSharing"/>), the client's tasks 13 and 10: 040A opens or closes the own
/// friend list for one friend and 040D shows a friend's list.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FriendSharingTestingRule>))]
public enum FriendSharingTestingRule
{
    /// <summary>040A is refused, 040D answers that the list is not open and every row of 040C reads Closed.</summary>
    Off,

    /// <summary>
    /// 040A is stored per friend and shown in the row's Open / Closed column of 040C; 040D shows the list of a friend who opened it.
    /// </summary>
    Retail,
}
