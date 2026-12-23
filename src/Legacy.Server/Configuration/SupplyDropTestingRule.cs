using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the second supply officer of a base drops.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SupplyDropTestingRule>))]
public enum SupplyDropTestingRule
{
    /// <summary>
    /// Two meat buns, or a weapon / gear chest when one of the base's supply officers was drawn to carry it; the supply officers are
    /// candidates of the chest draw.
    /// </summary>
    Chests,

    Test,
}
