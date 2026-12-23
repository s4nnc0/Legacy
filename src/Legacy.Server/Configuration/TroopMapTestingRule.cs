using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopMapTestingRule>))]
public enum TroopMapTestingRule
{
    /// <summary>No event 20; event 15 only when a returned formation comes again with its event 29.</summary>
    Off,

    /// <summary>Every populated seat is told.</summary>
    Shared,
}
