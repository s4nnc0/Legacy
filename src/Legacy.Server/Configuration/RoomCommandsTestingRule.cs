using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Two commands of the battle rooms and their lists that wait for an answer of the server (<see cref="Game.RoomCommands"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomCommandsTestingRule>))]
public enum RoomCommandsTestingRule
{
    /// <summary>0812 reaches no handler and is swallowed; a second 1201 of one entry is refused.</summary>
    Off,

    /// <summary>0812 is answered and the player named leaves the room (6D0D); a second 1201 gets the battlefields again.</summary>
    Retail,
}
