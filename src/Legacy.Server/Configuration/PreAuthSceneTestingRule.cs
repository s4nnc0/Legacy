using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a Game connection may send before its login (<see cref="Game.PreAuthScene"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PreAuthSceneTestingRule>))]
public enum PreAuthSceneTestingRule
{
    /// <summary>Every packet before the login runs its storage wait (a scene change under wait) and its handler.</summary>
    Off,

    /// <summary>Before the login only 00:01, 01:01 and 7F:01 run.</summary>
    Refuse,
}
