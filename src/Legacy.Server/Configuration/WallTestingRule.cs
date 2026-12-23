using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<WallTestingRule>))]
public enum WallTestingRule
{
    /// <summary>Every hit on a wall is ignored: the walls never break.</summary>
    Solid,

    /// <summary>A wall has 400 Life.</summary>
    Break,
}
