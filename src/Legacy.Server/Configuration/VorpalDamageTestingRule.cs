using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a vorpal hit deals to a player; the drain stays <see cref="VorpalTestingRule"/>'s.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VorpalDamageTestingRule>))]
public enum VorpalDamageTestingRule
{
    /// <summary>The vorpal minimum is a floor: the formula's damage when it is larger (Attack and Defense still count).</summary>
    Floor,

    /// <summary>
    /// The vorpal minimum itself, whatever the formula gives, then the Life correction (it hits through defense and does a set amount of
    /// damage).
    /// </summary>
    Fixed,
}
