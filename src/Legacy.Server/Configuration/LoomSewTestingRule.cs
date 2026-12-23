using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The House Loom's Sew: the third row of the client's Loom menu after Dye (287) and Add Element (288).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomSewTestingRule>))]
public enum LoomSewTestingRule
{
    /// <summary>A placed loom's menu is Dye and Add Element, and task 289 is answered.</summary>
    Off,

    /// <summary>A placed loom's menu is Dye, Add Element and Sew (287, 288, 289).</summary>
    InfiniteCloth,
}
