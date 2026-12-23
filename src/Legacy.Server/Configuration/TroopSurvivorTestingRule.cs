using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a soldier formation's survivors do when its return comes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TroopSurvivorTestingRule>))]
public enum TroopSurvivorTestingRule
{
    /// <summary>The survivors that are not fighting leave (event 33) and the whole formation comes back.</summary>
    Retire,

    /// <summary>The formation waits while a survivor stands; it comes back whole 5 s after the last one fell or left.</summary>
    Keep,
}
