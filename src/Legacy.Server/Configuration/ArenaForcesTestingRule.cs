using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which Forces meet in the Sergeant's Arena (task 259, room mode 0x10).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArenaForcesTestingRule>))]
public enum ArenaForcesTestingRule
{
    Any,

    /// <summary>
    /// One 1C02 row per other Force of the world, row +6 the enemy; an 0803 must be the creator's own Force against one of the Forces it
    /// was offered.
    /// </summary>
    Opposing,
}
