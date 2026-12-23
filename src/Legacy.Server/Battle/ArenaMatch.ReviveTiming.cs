using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static ReviveDelayTestingRule _reviveDelayRule = ReviveDelayTestingRule.Server;

    /// <summary>The client's own wait after its player's fall.</summary>
    public static readonly TimeSpan ClientReviveDelay = TimeSpan.FromMilliseconds(4000);

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseReviveDelayRule(ReviveDelayTestingRule rule) => _reviveDelayRule = rule;

    public static ReviveDelayTestingRule ReviveDelayRule => _reviveDelayRule;

    private readonly ReviveDelayTestingRule _reviveDelayMode = _reviveDelayRule;

    /// <summary>This match's wait after a fall.</summary>
    private TimeSpan ReviveWait => _reviveDelayMode == ReviveDelayTestingRule.Client ? ClientReviveDelay : ReviveDelay;
}
