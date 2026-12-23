using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a player's own element state reaches the other clients.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ElementStatesTestingRule>))]
public enum ElementStatesTestingRule
{
    /// <summary>C2S 16 is only counted; no event 40 is sent.</summary>
    Off,

    Freeze,
}
