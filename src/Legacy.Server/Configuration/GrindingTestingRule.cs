using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Rank up of a weapon copy.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GrindingTestingRule>))]
public enum GrindingTestingRule
{
    /// <summary>No Grinding row in any menu; a change of a copy's catalog id through the weapon service is refused.</summary>
    Off,

    /// <summary>
    /// Expert Grinding 383 in the Blacksmith's menu, right after Temper: the list (0A0B, 53 + 44·N bytes), the action (0A03, 30 bytes) and
    /// the result (0A03, 103 bytes).
    /// </summary>
    Blacksmith,
}
