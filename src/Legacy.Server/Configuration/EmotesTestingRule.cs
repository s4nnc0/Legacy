using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The emotes a player types in a town and in Battle Preparations (<see cref="Game.TownEmote"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EmotesTestingRule>))]
public enum EmotesTestingRule
{
    /// <summary>0502, 0577 and 030E reach no handler and are swallowed with their probe line.</summary>
    Off,

    /// <summary>The emotes every character has; the special ones stay silent, as for a character without them.</summary>
    Retail,

    All,
}
