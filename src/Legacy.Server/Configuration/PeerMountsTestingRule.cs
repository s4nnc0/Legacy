using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the others of a Generic scene see a player ride its animal (<see cref="Game.PeerMounts"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PeerMountsTestingRule>))]
public enum PeerMountsTestingRule
{
    /// <summary>The others are never told of a mount.</summary>
    Off,

    /// <summary>With peerCompanions shown.</summary>
    Linked,
}
