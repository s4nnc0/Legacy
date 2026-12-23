using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The House Loom (<see cref="Game.HouseLoom"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomTestingRule>))]
public enum LoomTestingRule
{
    /// <summary>No row on any Loom.</summary>
    Off,

    /// <summary>
    /// A placed Loom's menu carries Add Element (288): the gear list (head, torso, arms and legs; no cape), the scroll panel, the confirm
    /// with the client's own rate and the result.
    /// </summary>
    Element,

    ElementDye = 3,
}
