using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The starting elements of a melee battle's ordinary bases.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BaseElementsTestingRule>))]
public enum BaseElementsTestingRule
{
    /// <summary>Element 0 for every ordinary base whose data leaves it unset (6), the same on every battle.</summary>
    White,

    /// <summary>Drawn for every battle out of 0..5, each value alike.</summary>
    Pairs,

    PairsNeutralWhite,

    /// <summary>Drawn for every battle out of 0..5, each value alike, for every ordinary base on its own.</summary>
    Each,
}
