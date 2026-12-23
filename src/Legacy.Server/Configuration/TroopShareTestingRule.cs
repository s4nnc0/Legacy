using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopShareTestingRule>))]
public enum TroopShareTestingRule
{
    /// <summary>Each player's list by its nearest groups, every group as many as the roles allow.</summary>
    Off,

    /// <summary>With two or more players in a match that is not an Arena match.</summary>
    Smart,
}
