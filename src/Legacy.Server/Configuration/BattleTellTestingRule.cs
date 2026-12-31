using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>A tell (0506 of the town, 0574 of a room) to a character that is away in a battle (<see cref="Game.BattleTell"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleTellTestingRule>))]
public enum BattleTellTestingRule
{
    /// <summary>The character has no open Game connection.</summary>
    Off,

    Refuse,

    /// <summary>The line is kept and reaches the character as 6A08 kind 0 when it is back in the town.</summary>
    Hold,

    /// <summary>
    /// The line is shown in the battle at once, S2C event 50 on channel 1 with the listener's own place and "[name] " before the text.
    /// </summary>
    Live,
}
