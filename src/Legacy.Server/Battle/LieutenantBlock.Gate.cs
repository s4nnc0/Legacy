using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public static partial class LieutenantBlock
{
    private static LieutenantGateTestingRule _gateRule = LieutenantGateTestingRule.Off;

    /// <summary>The rule of every page and bootstrap built afterwards (set once at start).</summary>
    public static void UseGateRule(LieutenantGateTestingRule rule) => _gateRule = rule;

    public static LieutenantGateTestingRule GateRule => _gateRule;

    /// <summary>The seat's lieutenant as this battle's bootstrap carries it.</summary>
    public static LieutenantEntry? ForBattle(LieutenantEntry? entry, ArenaRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (_gateRule == LieutenantGateTestingRule.Off || entry is null || !LieutenantCatalog.IsAnimalType(entry.Type))
            return entry;
        return rules.Mode == PvpKind.Melee.BattleMode && ArenaBattleCodec.HasOfficerLife(rules) && rules.Map != 20 ? entry : null;
    }
}
