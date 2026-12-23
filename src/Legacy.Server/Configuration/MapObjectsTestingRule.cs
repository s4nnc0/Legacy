using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<MapObjectsTestingRule>))]
public enum MapObjectsTestingRule
{
    /// <summary>Every hit on a Gunpowder Case is ignored: it never breaks.</summary>
    Ignore,

    /// <summary>
    /// A Gunpowder Case has 70 Life; a player's hit of either team takes the structure damage, event 3 shows what is left to every client,
    /// and at 0 one event 46 breaks it.
    /// </summary>
    Retail,
}
