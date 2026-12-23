using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a PvP battle does inside its match lock for every class-65 report (<c>Battle/ArenaMatch.BattleLocks.cs</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleLocksTestingRule>))]
public enum BattleLocksTestingRule
{
    Legacy,

    /// <summary>The same lines, in the same order, written by the same thread once the match lock is released.</summary>
    Lean,
}
