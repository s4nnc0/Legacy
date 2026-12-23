using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What another player's 030C becomes for the others of its Generic scene (<see cref="Game.PeerStops"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PeerStopsTestingRule>))]
public enum PeerStopsTestingRule
{
    Walk,

    /// <summary>030C reaches the others as 680D (12 bytes: opcode, id, x, z, height, heading); 030D stays the same 680E.</summary>
    Stop,
}
