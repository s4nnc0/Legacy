using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The order of the rows of the House Loom's Dye list (task 287, <see cref="Game.LoomDyeList"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomDyeListTestingRule>))]
public enum LoomDyeListTestingRule
{
    /// <summary>The Dye lists Add Element's rows (the Wardrobe's first page, or the stock rows).</summary>
    FirstPage,

    DyeableFirst,
}
