using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a Game scene change does while the storage fails (<see cref="Game.GameLoginStorage"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GameLoginStorageTestingRule>))]
public enum GameLoginStorageTestingRule
{
    /// <summary>The handler runs at once; a storage failure in it closes the connection.</summary>
    Close,

    /// <summary>
    /// Before the handler one storage read of the character (the same call and breaker the login itself uses) checks that the storage
    /// answers.
    /// </summary>
    Wait,
}
