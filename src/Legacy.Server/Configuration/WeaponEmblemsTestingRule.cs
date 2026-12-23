using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The emblems of the battle's weapon copy in an Arena or Confront battle (<see cref="Battle.WeaponEmblems"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponEmblemsTestingRule>))]
public enum WeaponEmblemsTestingRule
{
    /// <summary>Wire 284 and 285 stay 0.</summary>
    Off,

    /// <summary>
    /// The battle copy's Emblem 1 (0..3: Thrust, Crescent, Moon, Pierce) and Emblem 6 (0..5: also Fan, Eclipse) go to wire 284 and 285 of
    /// its participant record.
    /// </summary>
    On,
}
