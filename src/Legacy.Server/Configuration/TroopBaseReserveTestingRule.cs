using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopBaseReserveTestingRule>))]
public enum TroopBaseReserveTestingRule
{
    /// <summary>The server keeps no reserve: event 8 = 60 before every event 15, so a squad returns without end.</summary>
    Off,

    /// <summary>Every Troops base holds a reserve of 60 per owner (60 again at its capture).</summary>
    Pool,
}
