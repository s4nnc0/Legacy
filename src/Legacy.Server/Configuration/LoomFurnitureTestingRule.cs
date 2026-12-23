using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The House's Masters Loom (<see cref="Game.HouseLoomFurniture"/>): House furniture template 226 of LoadData/4003/0000.bin table 1.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoomFurnitureTestingRule>))]
public enum LoomFurnitureTestingRule
{
    /// <summary>No furniture is given.</summary>
    Off,

    Masters,

    /// <summary>
    /// As <see cref="Masters"/>, with the Masters Loom's tier g at 10: no gear +level (catalog bytes 8..11, 0..10) is above it, so the
    /// confirm's rate never takes the branch above the tier.
    /// </summary>
    MastersAll,
}
