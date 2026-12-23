using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopMeterTestingRule _troopMeterRule = TroopMeterTestingRule.Hundred;

    /// <summary>The rule of every field built afterwards (set once at start).</summary>
    public static void UseTroopMeterRule(TroopMeterTestingRule rule) => _troopMeterRule = rule;

    public static TroopMeterTestingRule TroopMeterRule => _troopMeterRule;

    /// <summary>Soldiers per arrow under <see cref="TroopMeterTestingRule.TenSoldiers"/>.</summary>
    public const int SoldiersPerArrow = 10;

    private readonly TroopMeterTestingRule _troopMeter = _troopMeterRule;

    /// <summary>Per base: its soldiers (not squad leaders) felled since its last capture.</summary>
    private int[]? _troopSoldiers;

    /// <summary>The meter of a Troops base after one more member of <paramref name="baseIndex"/> fell.</summary>
    private byte TroopMeterAfter(int baseIndex, int knockouts, bool leader)
    {
        if (_troopMeter != TroopMeterTestingRule.TenSoldiers)
            return BaseCaptureMeter.AfterTroops(knockouts, TroopQuota);
        _troopSoldiers ??= new int[_bases.Length];
        if (!leader)
            _troopSoldiers[baseIndex]++;
        return (byte)Math.Clamp(_troopSoldiers[baseIndex] / SoldiersPerArrow, 0, BaseCaptureMeter.Arrows);
    }

    /// <summary>A capture starts the count again.</summary>
    private void ResetTroopSoldiers(int baseIndex)
    {
        if (_troopSoldiers is { } soldiers && baseIndex >= 0 && baseIndex < soldiers.Length)
            soldiers[baseIndex] = 0;
    }
}
