using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Honor of a finished Arena, Melee Confront or Mock Battle (<c>Battle.BattleReward</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleRewardsTestingRule>))]
public enum BattleRewardsTestingRule
{
    /// <summary>The Honor of the battle stays in the arena record only, a Mock Battle's as any other's.</summary>
    Off,

    /// <summary>A Mock Battle gives no Honor.</summary>
    Retail,
}
