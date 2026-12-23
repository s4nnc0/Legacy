using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The element added to a weapon copy (Add Element) in an Arena or Confront battle (<see cref="Battle.WeaponImbue"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponElementTestingRule>))]
public enum WeaponElementTestingRule
{
    /// <summary>Participant record wire 54..56 and 290 stay 0; the element's share knows no weapon element.</summary>
    Off,

    /// <summary>
    /// The frozen copy's element goes into its participant record: wire 54 type, 55 level, 56 elemental blue bars and wire 290 = type · 16
    /// + level.
    /// </summary>
    On,
}
