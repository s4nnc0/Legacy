using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Under <see cref="LeechTestingRule.Retail"/>: the heal is this share (percent) of the Life the hit took as shown.</summary>
    public const int LeechRetailPercent = 2;

    /// <summary>Per participant: the hundredths of a Life point its Leech hits gave and did not heal yet (always below 100).</summary>
    private readonly int[] _leechCarry = new int[ArenaBattleCodec.RoleCount];

    private void LeechRetail(int attacker, int dealtShown, Dictionary<long, List<byte[]>> outbound)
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
        if (_health[attacker] == 0 || _health[attacker] >= _maximum[attacker])
            return;
        var carry = _leechCarry[attacker] + dealtShown * LeechRetailPercent;
        _leechCarry[attacker] = carry % 100;
        var before = _health[attacker];
        HealPlayer(attacker, carry / 100, outbound);
        if (_leechTrace++ < LeechTraceLimit)
            AuthorityLine($"Leech: p{attacker} +{_health[attacker] - before} (dealt {dealtShown} shown, {LeechRetailPercent} %, " +
                $"carry {_leechCarry[attacker]}/100): Life {_health[attacker]}/{_maximum[attacker]}.");
    }

    /// <summary>The start line under <see cref="LeechTestingRule.Retail"/>, with what keeps it from its effect.</summary>
    private static string LeechRetailStartLine(AdvanceEffectsTestingRule advanceEffects, NpcBarsTestingRule npcBars) =>
        $"Leech: Retail (a hit heals its Leech user {LeechRetailPercent} % of the Life it took as the clients are shown it, " +
        "fractions carried to its next hit; nothing while the user's Musou runs or at full Life" +
        (npcBars == NpcBarsTestingRule.Proportional ? "" : "; npcBars raw: an NPC outside the short bars shows the server's Life") +
        (advanceEffects == AdvanceEffectsTestingRule.Table ? "" : "; no effect: advanceEffects is off") + ").";
}
