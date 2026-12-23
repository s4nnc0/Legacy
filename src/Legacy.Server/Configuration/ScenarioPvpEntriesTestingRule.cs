using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Which entry rows of the PvP battles a character of scenario 10 may open once its First Battle (task 573) is over
/// (<c>Game.Scenario.ScenarioPvpEntries</c>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScenarioPvpEntriesTestingRule>))]
public enum ScenarioPvpEntriesTestingRule
{
    /// <summary>Every entry row keeps its native refusal.</summary>
    Closed,

    /// <summary>The Clerk's Mock Battle (0801 task 68) opens after the First Battle.</summary>
    Mock,

    /// <summary>
    /// As <see cref="Mock"/>, and the Marshal's Melee (0801 task 61) and the Melee Receptionist's Quick Melee (0817 task 333).
    /// </summary>
    Melee,

    /// <summary>As <see cref="Melee"/>, and the Sergeant's Arena (1C01 task 259).</summary>
    All,
}
