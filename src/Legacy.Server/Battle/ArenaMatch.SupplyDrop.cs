using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static SupplyDropTestingRule _supplyDropRule = SupplyDropTestingRule.Chests;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseSupplyDropRule(SupplyDropTestingRule rule) => _supplyDropRule = rule;

    public static SupplyDropTestingRule SupplyDropRule => _supplyDropRule;

    private readonly SupplyDropTestingRule _supplyDrop = _supplyDropRule;

    /// <summary>Whether a source may be drawn to carry a chest: field officers always, supply officers only under Chests.</summary>
    private bool ChestCandidate(CampaignNpcSource source) =>
        source.Role == CampaignUnitRole.Field ||
        source.Role == CampaignUnitRole.SupplyOfficer && _supplyDrop == SupplyDropTestingRule.Chests;

    /// <summary>True when the second supply officer drops the healing item +100 (kind 24).</summary>
    private bool SupplyDropsHealing => _supplyDrop == SupplyDropTestingRule.Test;
}
