using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Header byte 0 of the 13:02 Results of a Mock Battle (battle mode 0) (<c>Game.ArenaResultsProtocol</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MockResultsTestingRule>))]
public enum MockResultsTestingRule
{
    /// <summary>Header byte 0 = 5 as every Confront's, the title "BATTLE OF" the battlefield.</summary>
    Battle,

    Retail,
}
