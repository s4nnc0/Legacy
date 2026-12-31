using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What becomes of the NPC groups of a player whose client has gone silent while its Battle connection stays open
/// (<see cref="Battle.ArenaMatch"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SilentOwnerTestingRule>))]
public enum SilentOwnerTestingRule
{
    /// <summary>A silent client keeps its groups and gets new ones until its connection closes.</summary>
    Keep,

    HandOver,
}
