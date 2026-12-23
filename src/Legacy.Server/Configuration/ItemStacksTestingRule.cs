using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How many of one item a character may hold.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ItemStacksTestingRule>))]
public enum ItemStacksTestingRule
{
    /// <summary>5 of an item, gems 50, Ore 255; the catalogs send 5 and the item shelves a header of 0, 0.</summary>
    Five,

    /// <summary>50 of every item but the gems and Ore, the Large Tool Chest's capacity.</summary>
    ToolChest,

    /// <summary>As <see cref="ToolChest"/> with 255 in place of 50, the most a u8 quantity of the client holds.</summary>
    ClientMax,
}
