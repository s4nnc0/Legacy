using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The dyes of the House Loom's Dye (<see cref="Game.LoomDyes"/>): Powdered Dye (175) and Liquid Dye (176) of LoadData/4003/0000.bin table
/// 6 (field 7 = 2, the 600 gold tier).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomDyesTestingRule>))]
public enum LoomDyesTestingRule
{
    /// <summary>No shop sells a dye.</summary>
    Off,

    /// <summary>
    /// The Merchant's Purchase lists Powdered Dye (175) and Liquid Dye (176) too, at 600 gold each (table 6 field 7 = 2), between Ginseng
    /// (75) and Vorpal Ward (289).
    /// </summary>
    Merchant,
}
