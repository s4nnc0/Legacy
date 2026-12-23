using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a player's lieutenant leaves when an enemy player fells it (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantDropTestingRule>))]
public enum LieutenantDropTestingRule
{
    /// <summary>Nothing, and no roll is drawn.</summary>
    Off,

    /// <summary>
    /// 0 to 3 flasks (kind 20), each number as likely, at the place of the body, at most one roll in 40 s for each lieutenant.
    /// </summary>
    Flasks,
}
