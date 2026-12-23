using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The menu on another player and the Friends class (<see cref="Game.Friends"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FriendsTestingRule>))]
public enum FriendsTestingRule
{
    /// <summary>
    /// The menu on another player starts no task (0A11 task -1), 040C is an empty list and the other requests are answered.
    /// </summary>
    Off,

    Retail,
}
