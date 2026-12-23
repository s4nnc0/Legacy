using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How a Troops base's capture meter moves.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TroopMeterTestingRule>))]
public enum TroopMeterTestingRule
{
    /// <summary>8 × the base's K.O.s / 100, every member of its squads counted (an arrow per 12.5).</summary>
    Hundred,

    /// <summary>
    /// One arrow per 10 soldiers of the base felled, the squads' leaders not counted (one tile for every 10 soldiers felled).
    /// </summary>
    TenSoldiers,
}
