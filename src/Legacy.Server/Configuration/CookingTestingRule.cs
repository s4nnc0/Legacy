using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The Cooking recipes a character knows (<see cref="Game.Cooking"/>): Info ▸ Personal ▸ Recipe, C2S 0A 0B task 489, drawn from the
/// client's own 36 recipes of LoadData/4003/0000.bin table 24.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CookingTestingRule>))]
public enum CookingTestingRule
{
    Off,

    /// <summary>Task 489 lists the three starting recipes with the materials, the Ore and the gold the character holds.</summary>
    Recipes,
}
