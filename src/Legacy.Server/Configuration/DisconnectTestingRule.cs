using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a Confront does when a player's client leaves.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DisconnectTestingRule>))]
public enum DisconnectTestingRule
{
    /// <summary>A team with no player left loses at once.</summary>
    Forfeit,

    /// <summary>
    /// The leaver becomes the client's COM (S2C event 25), stays on the field without an owner, takes hits and is K.O.'d like a commander;
    /// the battle goes on while a player is connected.
    /// </summary>
    Stand,
}
