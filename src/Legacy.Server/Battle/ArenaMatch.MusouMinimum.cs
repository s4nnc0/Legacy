using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static MusouMinimumTestingRule _musouMinimumRule = MusouMinimumTestingRule.Formula;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseMusouMinimumRule(MusouMinimumTestingRule rule) => _musouMinimumRule = rule;

    public static MusouMinimumTestingRule MusouMinimumRule => _musouMinimumRule;

    private readonly MusouMinimumTestingRule _musouMinimum = _musouMinimumRule;

    /// <summary>The gain of a hit on one enemy under this match's rule.</summary>
    private bool GainForHitUnderRule(int participant, BattleMusouGauge gauge, int power, out int gain)
    {
        // Wither (another player's lock) and Fury (the gain twice), ArenaMatch.AdvanceEffects.cs.
        if (WitherLocks(participant))
        {
            gain = 0;
            return false;
        }
        var gained = _musouMinimum == MusouMinimumTestingRule.One ? gauge.GainForHitAtLeastOne(power, out gain) : gauge.GainForHit(power, out gain);
        if (gained && (AdvanceEffectsOn && AdvanceInForce(participant) == FuryAdvance || SkillFury(participant)) && gauge.Regenerate(gain))
            gain *= 2;
        return gained;
    }
}
