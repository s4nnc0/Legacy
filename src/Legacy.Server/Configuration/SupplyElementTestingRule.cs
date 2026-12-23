using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The element a supply base is launched with.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SupplyElementTestingRule>))]
public enum SupplyElementTestingRule
{
    /// <summary>
    /// 0200.bin's own value, 5 (Lightning) for every one of its 272 supply bases: yellow flames, and a hit from inside one's own standing
    /// supply base carries lightning.
    /// </summary>
    Lightning,

    /// <summary>0: white flames and no hit element.</summary>
    White,
}
