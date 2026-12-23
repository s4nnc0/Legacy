using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether another player's animal reaches the others of its Generic scene (<see cref="Game.PeerCompanions"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PeerCompanionsTestingRule>))]
public enum PeerCompanionsTestingRule
{
    /// <summary>Another player's animal is never sent.</summary>
    Off,

    /// <summary>
    /// The animal that follows a player in a Generic scene is its own body 0x04000000 | the player's id for the others there.
    /// </summary>
    Shown,
}
