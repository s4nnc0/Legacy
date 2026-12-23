using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<GarrisonLogTestingRule>))]
public enum GarrisonLogTestingRule
{
    /// <summary>A <c>garrison:</c> line each step a garrison waits for a player, at most 100 a match (the log before).</summary>
    Lines,

    /// <summary>One line closes each stay of a player at a base.</summary>
    Summary,
}
