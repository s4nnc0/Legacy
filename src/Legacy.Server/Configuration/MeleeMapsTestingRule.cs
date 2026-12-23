using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Which terrains the Marshal's Melee (task 61, room mode 1) and the Clerk's Mock Battle (task 68, room mode 0) offer, and the time limit
/// of each.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<MeleeMapsTestingRule>))]
public enum MeleeMapsTestingRule
{
    /// <summary>Plains (0), Stronghold (9) and Stronghold 2 (19), eleven minutes each, in Melee and Mock alike.</summary>
    Today,

    /// <summary>The thirteen 4v4 terrains of retail Melee.</summary>
    Retail,

    All,

    /// <summary>
    /// All 20 Arena terrains for Mock, and 18 compatible terrains for Melee (excluding the native objective overrides on 3 and 13).
    /// </summary>
    AllMaps,
}
