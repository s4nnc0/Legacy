using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Temper and Elemental Durability a weapon record shows.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponDurabilityTestingRule>))]
public enum WeaponDurabilityTestingRule
{
    /// <summary>The copy's saved bytes (0 for every copy: the tempered rows draw an empty, black bar).</summary>
    Raw,

    /// <summary>
    /// Every record shows Temper Durability 100 (record byte 33), and Elemental Durability 100 (byte 37) when the copy has an element;
    /// nothing is saved.
    /// </summary>
    Full,

    Wear,
}
