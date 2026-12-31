using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// When the Elemental Guard's echo goes out after a player's request (<see cref="Battle.ArenaMatch"/>): C2S event 3 = 1 asks for it and S2C
/// event 39 with flag 0x2000 to every client gives it.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuardEchoTestingRule>))]
public enum GuardEchoTestingRule
{
    OneSecond,

    HalfSecond,

    /// <summary>0.35 s: a faster charge-block activation.</summary>
    Fast,
}
