using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where a Campaign battle runs (<see cref="Battle.Split.PveRules"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleProcessPveTestingRule>))]
public enum BattleProcessPveTestingRule
{
    /// <summary>
    /// In the town's own process, on <c>battle.port</c>: the 080A confirm arms the town's Battle lease and plan, and 6C01 names
    /// <c>battle.port</c>.
    /// </summary>
    InProcess,

    /// <summary>
    /// In the Battle process (<c>serve-battle</c>) when the link is in mode Place and healthy: the confirm arms the town's own lease and
    /// plan as under inProcess and sends CreateSolo.
    /// </summary>
    Separate,
}
