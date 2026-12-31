using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How often the clock of a PvP battle looks at it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleTickTestingRule>))]
public enum BattleTickTestingRule
{
    /// <summary>One tick every 250 ms.</summary>
    Four,

    /// <summary>A step every 50 ms; every fifth is the full tick.</summary>
    Twenty,

    /// <summary>A step every 16.7 ms, as the client's own simulation; every fifteenth is the full tick.</summary>
    Sixty,
}
