using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The element the House Loom put on a worn gear piece, in battle (<see cref="Game.GearCrafts"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearElementTestingRule>))]
public enum GearElementTestingRule
{
    /// <summary>A worn piece resists with its built-in element only.</summary>
    Off,

    On,
}
