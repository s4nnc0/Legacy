using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The speed field of the 682E answer to a player's 033F (<see cref="Game.GameProtocolProcessor"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MountSpeedTestingRule>))]
public enum MountSpeedTestingRule
{
    /// <summary>84 (840.0, the run speed).</summary>
    Run,

    /// <summary>150 (1500.0) in the mount.</summary>
    Ride150,

    /// <summary>180 (1800.0) in the mount.</summary>
    Ride180,
}
