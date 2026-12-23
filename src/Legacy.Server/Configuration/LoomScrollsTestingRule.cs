using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The element scrolls the House Loom's Add Element offers and takes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomScrollsTestingRule>))]
public enum LoomScrollsTestingRule
{
    /// <summary>The saved scrolls.</summary>
    Off,

    Infinite,
}
