using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The gear slots of a body part.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearSlotsTestingRule>))]
public enum GearSlotsTestingRule
{
    /// <summary>Capacity 0 in every gear roster; the closet's fixed page is 89 rows (a worn piece outside them row 90).</summary>
    Off,

    Max,
}
