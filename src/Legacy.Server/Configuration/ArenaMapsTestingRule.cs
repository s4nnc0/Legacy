using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The terrains the Sergeant's Arena (task 259, room mode 0x10, battle mode 16) offers.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArenaMapsTestingRule>))]
public enum ArenaMapsTestingRule
{
    /// <summary>
    /// Shui Xian Village (map 17) alone: the one map of the 1C02 row, the one time of 1C01, the one map an Arena 0803 may name; an Arena
    /// battle has no bases and unnamed officers.
    /// </summary>
    ShuiXian,

    /// <summary>Shui Xian Village and Stronghold (map 9).</summary>
    Stronghold,

    /// <summary>As <see cref="Stronghold"/>, with Stronghold 2 (map 19) as well.</summary>
    BothStrongholds,

    RetailMelee,

    /// <summary>The twenty maps the create panel can list for the Arena: Shui Xian Village first, then 0..16, 18 and 19.</summary>
    AllMaps,
}
