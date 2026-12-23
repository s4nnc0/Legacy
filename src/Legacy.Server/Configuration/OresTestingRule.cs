using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Ore 174 the crafting panels show and take.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OresTestingRule>))]
public enum OresTestingRule
{
    /// <summary>The saved Ore.</summary>
    Off,

    Infinite,
}
