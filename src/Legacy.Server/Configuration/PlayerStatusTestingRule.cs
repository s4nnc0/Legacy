using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Status on another player (<see cref="Game.PlayerStatus"/>): row 53 of the menu on a player's body.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlayerStatusTestingRule>))]
public enum PlayerStatusTestingRule
{
    /// <summary>Row 53 is not in the menu and 0313 reaches no handler.</summary>
    Off,

    /// <summary>Row 53 leads the menu on another player and 0313 is answered with that player's record.</summary>
    Retail,
}
