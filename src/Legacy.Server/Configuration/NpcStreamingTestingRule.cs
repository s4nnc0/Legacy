using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How the shared NPC roles go to the players.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcStreamingTestingRule>))]
public enum NpcStreamingTestingRule
{
    /// <summary>By the groups' homes, with the role balance.</summary>
    Radius,

    /// <summary>
    /// The garrison of the base a player stands in first, then the nearest groups; a group in front of a player, fighting, or guarding an
    /// occupied base is never taken back.
    /// </summary>
    Nearest,

    /// <summary>
    /// As <see cref="Nearest"/>, and the garrison of the enemy or neutral base a player approaches is asked before the player comes in.
    /// </summary>
    Garrison,
}
