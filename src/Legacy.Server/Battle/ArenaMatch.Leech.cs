using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LeechTestingRule _leechRule = LeechTestingRule.Fifth;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseLeechRule(LeechTestingRule rule) => _leechRule = rule;

    public static LeechTestingRule LeechRule => _leechRule;

    private readonly LeechTestingRule _leech = _leechRule;

    /// <summary>Under <see cref="LeechTestingRule.Shown"/>: the heal is this share (percent) of the Life the hit took as shown.</summary>
    public const int LeechPercent = 10;

    private const int LeechTraceLimit = 40;
    private int _leechTrace;

    /// <summary>An NPC role's Life as the clients are shown it (before the hit: its group is gone after a fall).</summary>
    private int ShownForLeech(ushort role, ushort life) => ShownLife(role, life);

    private void LeechShown(int attacker, int dealtShown, Dictionary<long, List<byte[]>> outbound)
    {
        if (!AdvanceEffectsOn || dealtShown <= 0 || attacker is < 0 or >= ArenaBattleCodec.RoleCount || _down[attacker] ||
            AdvanceInForce(attacker) != LeechAdvance)
            return;
        if (_seats[attacker]?.Musou is { Active: true })
        {
            if (_leechTrace++ < LeechTraceLimit)
                AuthorityLine($"Leech: p{attacker} refused: Musou (dealt {dealtShown} shown).");
            return;
        }
        var heal = Math.Max(1, dealtShown * LeechPercent / 100);
        var before = _health[attacker];
        HealPlayer(attacker, heal, outbound);
        if (_leechTrace++ < LeechTraceLimit)
            AuthorityLine($"Leech: p{attacker} +{_health[attacker] - before} (dealt {dealtShown} shown): Life {_health[attacker]}/{_maximum[attacker]}.");
    }

    /// <summary>The start line: the rule, what it heals, and when advanceEffects or npcBars keep it from its effect.</summary>
    public static string LeechStartLine(LeechTestingRule leech, AdvanceEffectsTestingRule advanceEffects, NpcBarsTestingRule npcBars) =>
        leech == LeechTestingRule.Retail ? LeechRetailStartLine(advanceEffects, npcBars) :
        leech == LeechTestingRule.Shown
            ? $"Leech: Shown (a hit heals its Leech user {LeechPercent} % of the Life it took as the clients are shown it, at least 1; " +
              "nothing while the user's Musou runs" +
              (npcBars == NpcBarsTestingRule.Proportional ? "" : "; npcBars raw: an NPC outside the short bars shows the server's Life") +
              (advanceEffects == AdvanceEffectsTestingRule.Table ? "" : "; no effect: advanceEffects is off") + ")."
            : "Leech: Fifth (a hit heals its Leech user a fifth of the Life it took in the server's scale, Musou too).";
}
