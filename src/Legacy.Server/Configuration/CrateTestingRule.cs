using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the wooden boxes (scene kind 9) of a PvP battle hold.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CrateTestingRule>))]
public enum CrateTestingRule
{
    /// <summary>Two boxes hide a leather pouch and two an Imperial Seal.</summary>
    Table,

    /// <summary>
    /// The boxes hold a 10 s Musou item, a full Life item, a meat bun or nothing, grilled meat belongs to the boxes, and the boxes hide 2
    /// weapon boxes and 1 gear pouch.
    /// </summary>
    Test,
}
