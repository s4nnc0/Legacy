using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The close of a finished Battle connection once its character is back on the Game server
/// (<see cref="Battle.BattleConnectionRetirement"/>, <see cref="Battle.BattleRetireClose"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleRetireCloseTestingRule>))]
public enum BattleRetireCloseTestingRule
{
    /// <summary>The close is the Battle connection's own Cancel.</summary>
    Legacy,

    Guarded,
}
