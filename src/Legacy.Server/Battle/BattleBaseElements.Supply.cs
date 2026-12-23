using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public static partial class BattleBaseElements
{
    private static SupplyElementTestingRule _supplyRule = SupplyElementTestingRule.Lightning;

    /// <summary>The rule of every battle launched afterwards (set once at start).</summary>
    public static void UseSupplyRule(SupplyElementTestingRule rule) => _supplyRule = rule;

    public static SupplyElementTestingRule SupplyRule => _supplyRule;

    /// <summary>A supply base under <see cref="SupplyElementTestingRule.White"/> gets element 0; any other base is left as it is.</summary>
    private static CampaignMeleeBase SupplyLaunchElement(CampaignMeleeBase item) =>
        item.IsSupply && _supplyRule == SupplyElementTestingRule.White && item.Affinity != None ? item with { Affinity = None } : item;
}
