using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static VorpalDamageTestingRule _vorpalDamageRule = VorpalDamageTestingRule.Floor;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseVorpalDamageRule(VorpalDamageTestingRule rule) => _vorpalDamageRule = rule;

    public static VorpalDamageTestingRule VorpalDamageRule => _vorpalDamageRule;

    private readonly VorpalDamageTestingRule _vorpalDamage = _vorpalDamageRule;

    private int VorpalOnPlayer(int damage, int minimum) =>
        _vorpalDamage == VorpalDamageTestingRule.Fixed ? minimum : Math.Max(damage, minimum);
}
