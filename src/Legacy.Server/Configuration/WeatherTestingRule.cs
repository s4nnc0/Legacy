using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a battle has weather.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherTestingRule>))]
public enum WeatherTestingRule
{
    /// <summary>World byte 6 is 0 and no event 5 goes: every battle is clear.</summary>
    Off,

    /// <summary>
    /// A battle where a participant (either team) carries a rain item rains for its whole length: world byte 6 = 2 in every bootstrap of it
    /// (a reconnection's too); no event 5.
    /// </summary>
    Bootstrap,

    /// <summary>
    /// A battle where a participant carries a rain item rains: event 5 = 2 in each seat's population answer (02:07), after event 43.
    /// </summary>
    Event,

    /// <summary>
    /// As <see cref="Event"/>, and the rain ends once: event 5 = 0 to every populated seat at a moment seeded by the match id between 35 %
    /// and 65 % of the time limit.
    /// </summary>
    EventTimed,

    /// <summary>Weighted weather rotation and environmental season/time at match launch.</summary>
    RandomCycle,
}
