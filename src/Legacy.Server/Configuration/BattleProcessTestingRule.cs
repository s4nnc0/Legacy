using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where the Arena, Melee Confront and Mock battles run (<see cref="Battle.Split.BattleProcess"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleProcessTestingRule>))]
public enum BattleProcessTestingRule
{
    /// <summary>
    /// In the town's own process, on <c>battle.port</c>: no link, no thread, no socket and no state of the Battle process; 6C01 names
    /// <c>battle.port</c>.
    /// </summary>
    InProcess,

    Separate,
}

/// <summary>Where a battle goes when the Battle process cannot take it (<see cref="BattleProcessLinkOptions.Fallback"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleProcessFallback>))]
public enum BattleProcessFallback
{
    /// <summary>The town's own Battle port (<c>battle.port</c>), as under <see cref="BattleProcessTestingRule.InProcess"/>.</summary>
    InProcess,
}
