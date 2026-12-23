using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The world the Melee rows, the Quick Melee and the Arena's opposing rows offer a character of scenario 10
/// (<c>Game.Scenario.ScenarioPvpWorld</c>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScenarioPvpWorldTestingRule>))]
public enum ScenarioPvpWorldTestingRule
{
    /// <summary>Every PvP row offers the Forces of the Campaign world.</summary>
    Preview,

    Scenario,
}
