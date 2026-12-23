using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The Melee objectives a Melee (room mode 1) or Mock (room mode 0) room keeps, one flag per objective: <c>"meleeModes": "capture,
/// defeat"</c>.
/// </summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<MeleeModesTestingRule>))]
public enum MeleeModesTestingRule
{
    /// <summary>Every Melee and Mock room and battle is a Confront.</summary>
    None = 0,

    /// <summary>Suppress Enemy (0) and Suppress All (3).</summary>
    Capture = 1,

    /// <summary>Fighting Strength (8).</summary>
    Destroy = 2,

    /// <summary>Defeat 2,000 (2) and 3,000 (4) enemies.</summary>
    Defeat = 4,

    /// <summary>Receive Treasure (6).</summary>
    Search = 8,

    /// <summary>Unknown 1 / 2 (request 10 / 11).</summary>
    Unknown = 16,

    /// <summary>Defeat Officer (1, the enemy leader).</summary>
    Leader = 32,
}
