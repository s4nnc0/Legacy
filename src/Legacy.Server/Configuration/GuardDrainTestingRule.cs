using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a held Elemental Guard costs its player Musou (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuardDrainTestingRule>))]
public enum GuardDrainTestingRule
{
    /// <summary>No drain: the gauge stays the player's own while it guards.</summary>
    Off,

    /// <summary>10 Musou a second while the guard is held.</summary>
    TenPerSecond,

    /// <summary>25 Musou a second while the guard is held.</summary>
    TwentyFivePerSecond,
}
