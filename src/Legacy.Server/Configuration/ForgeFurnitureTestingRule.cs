using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The House's Large Forge (<see cref="Game.HouseForgeFurniture"/>): House furniture template 78 of LoadData/4003/0000.bin table 1.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ForgeFurnitureTestingRule>))]
public enum ForgeFurnitureTestingRule
{
    /// <summary>No furniture is given.</summary>
    Off,

    Large,
}
