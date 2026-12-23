using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopReturnTestingRule>))]
public enum TroopReturnTestingRule
{
    /// <summary>A returned formation waits in the list like any group: rings of 20, officers first, then the distance.</summary>
    Queue,

    /// <summary>
    /// A returned formation whose home is within 20 authored units of a player goes right after that player's garrison and the officers of
    /// its nearest ring, the nearest first.
    /// </summary>
    First,

    /// <summary><see cref="First"/>, and in a Campaign battle the dot of a returned formation at once.</summary>
    FirstShown,
}
