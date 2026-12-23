using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Whether the server measures how long the town's shared locks keep a thread waiting (<see cref="Diagnostics.LockProbe"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LockProbeTestingRule>))]
public enum LockProbeTestingRule
{
    /// <summary>Nothing is counted and nothing is started: each probed lock is taken.</summary>
    Off,

    /// <summary>Each probed acquisition first tries the lock without waiting.</summary>
    Log,
}
