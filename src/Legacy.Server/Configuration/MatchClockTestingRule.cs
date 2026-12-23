using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a battle's 250 ms clock does when one tick throws (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MatchClockTestingRule>))]
public enum MatchClockTestingRule
{
    /// <summary>The clock stops for good: no time limit, no settlement, and the seats stay registered.</summary>
    Stop,

    /// <summary>The tick is logged and the clock goes on.</summary>
    Resilient,

    ResilientFinish,
}
