using System.Text.Json;
using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The force table under the place name at the top left of a plaza or a house (<see cref="Game.TownForceTable"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TownForceTableTestingRule>))]
public enum TownForceTableTestingRule
{
    /// <summary>03:01 carries no rows (wire 51 = 0): the client draws the table's background only.</summary>
    Off,

    /// <summary>The rows of the Campaign world when the server starts.</summary>
    CampaignWorld,
}

/// <summary>The configuration's names of <see cref="TownForceTableTestingRule"/>, for the refusal of an undefined value.</summary>
public static class TownForceTableTestingRules
{
    public static string Allowed
    {
        get
        {
            var names = Enum.GetNames<TownForceTableTestingRule>().Select(JsonNamingPolicy.CamelCase.ConvertName).ToArray();
            return names.Length < 2 ? string.Concat(names) : $"{string.Join(", ", names[..^1])} or {names[^1]}";
        }
    }
}
