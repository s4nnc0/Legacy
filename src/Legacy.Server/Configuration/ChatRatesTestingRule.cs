using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// How fast one Game connection may send the town chat requests 0501 (say), 0504 (shout) and 0506 (tell), and how many shouts one Generic
/// scene relays (<see cref="Game.ChatRateLimiter"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChatRatesTestingRule>))]
public enum ChatRatesTestingRule
{
    /// <summary>No limit: every say, shout and tell a connection sends reaches its handler.</summary>
    Off,

    PerConnection,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChatRateOptions
{
    /// <summary>
    /// Says one connection may send at once: the five the client sends at most, and one for a second of delay on the way.
    /// </summary>
    public int SayBurst { get; init; } = 6;

    /// <summary>Says one connection gets back a minute (about one a second).</summary>
    public int SayPerMinute { get; init; } = 60;

    /// <summary>Shouts without a place of the town-wide shout one connection may send at once.</summary>
    public int ShoutBurst { get; init; } = 2;

    /// <summary>Such shouts one connection gets back a minute (one every five seconds).</summary>
    public int ShoutPerMinute { get; init; } = 12;

    /// <summary>Tells one connection may send at once: the five the client sends at most.</summary>
    public int TellBurst { get; init; } = 5;

    /// <summary>Tells one connection gets back a minute (about two a second).</summary>
    public int TellPerMinute { get; init; } = 120;

    /// <summary>Such shouts one Generic scene relays at once, every connection of the scene together.</summary>
    public int SceneShoutBurst { get; init; } = 20;

    /// <summary>Such shouts one Generic scene gets back a minute, every connection together.</summary>
    public int SceneShoutPerMinute { get; init; } = 120;
}
