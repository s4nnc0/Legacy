using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How long a Game connection may live (<see cref="Transport.GameConnectionLifetime"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GameLifetimeTestingRule>))]
public enum GameLifetimeTestingRule
{
    /// <summary>Two hours from the connect, whatever the client does; a player in the town for longer is cut.</summary>
    Capped,

    /// <summary>
    /// No total limit: the connection closes after <see cref="Transport.GameConnectionLifetime.IdleWindow"/> without a complete packet.
    /// </summary>
    Idle,
}
