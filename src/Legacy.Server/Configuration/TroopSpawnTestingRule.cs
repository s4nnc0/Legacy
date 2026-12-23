using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<TroopSpawnTestingRule>))]
public enum TroopSpawnTestingRule
{
    /// <summary>The roles go to the waiting groups until the last one is used.</summary>
    Full,

    /// <summary>
    /// The last 15 free roles go only to the garrison a player stands in and to the groups within 30 authored units of that player.
    /// </summary>
    Reserve,
}
