using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The chat lines a player types in Battle Preparations (<see cref="Game.RoomChat"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomChatTestingRule>))]
public enum RoomChatTestingRule
{
    /// <summary>Every room chat line reaches no handler and is swallowed with its probe line.</summary>
    Off,

    /// <summary>The room chat lines go to <see cref="Game.RoomChat"/> before the town's handlers.</summary>
    Retail,
}
