using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How long an Arena battle (map 17, mode 0x10) lasts (<see cref="Game.ArenaWireCodec"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArenaTimeTestingRule>))]
public enum ArenaTimeTestingRule
{
    Retail,

    /// <summary>
    /// Ten minutes: the preview of map 17 (under every arenaMaps value), the room's time limit and the match's rules carry 600 s; Melee and
    /// Mock battles keep their own times.
    /// </summary>
    TenMinutes,
}
