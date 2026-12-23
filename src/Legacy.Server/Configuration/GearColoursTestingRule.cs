using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Loom's colour of a worn gear piece on the character (<see cref="Game.GearColours"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearColoursTestingRule>))]
public enum GearColoursTestingRule
{
    /// <summary>Every piece is drawn in its own colour.</summary>
    Off,

    Town,

    /// <summary>As town, and in battle too.</summary>
    Battle = 3,
}
