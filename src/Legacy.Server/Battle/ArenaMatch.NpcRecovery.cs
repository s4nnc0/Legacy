using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static NpcRecoveryTestingRule _npcRecoveryRule = NpcRecoveryTestingRule.Element;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseNpcRecoveryRule(NpcRecoveryTestingRule rule) => _npcRecoveryRule = rule;

    public static NpcRecoveryTestingRule NpcRecoveryRule => _npcRecoveryRule;

    private readonly NpcRecoveryTestingRule _npcRecovery = _npcRecoveryRule;

    /// <summary>The NPCs' multiplier in <paramref name="home"/>: the players' under Element, 1 under Plain.</summary>
    private int NpcRecoveryFactorOf(CampaignMeleeBase home) =>
        _npcRecovery == NpcRecoveryTestingRule.Plain ? 1 : RecoveryFactorOf(home);
}
