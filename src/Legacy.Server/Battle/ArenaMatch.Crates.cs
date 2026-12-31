using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static CrateTestingRule _crateRule = CrateTestingRule.Table;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseCrateRule(CrateTestingRule rule) => _crateRule = rule;

    public static CrateTestingRule CrateRule => _crateRule;

    private readonly CrateTestingRule _crates = _crateRule;

    public const int TestWeaponChests = 0;
    public const int TestGearChests = 0;
    public const int TestCrateRoll = 5;

    private bool HideTestTreasures(List<byte> crates)
    {
        if (_crates != CrateTestingRule.Test)
            return false;
        foreach (var (kind, count) in new[] { (WeaponChestKind, TestWeaponChests), (GearChestKind, TestGearChests) })
            for (var chest = 0; chest < count && crates.Count > 0; chest++)
            {
                var pick = Roll(crates.Count);
                _sceneTreasure[crates[pick]] = kind;
                crates.RemoveAt(pick);
            }
        return true;
    }

    /// <summary>What an ordinary box drops under this match's rule.</summary>
    private byte[] CrateContents() => _crates == CrateTestingRule.Test
        ? TestCrateContents(Roll(TestCrateRoll))
        : Roll(CrateRoll) switch
        {
            0 => [AxeKind],
            1 => [ArmorKind],
            2 => [BootsKind],
            3 => [CampaignBattleRuntime.BunKind, CampaignBattleRuntime.BunKind],
            4 => [HealingKind],
            5 => [MeatKind],
            6 => [FullLifeKind],
            _ => [WineKind],
        };

    internal static byte[] TestCrateContents(int roll) => roll switch
    {
        0 => [ImperialSealKind],
        1 => [FullLifeKind],
        2 => [MeatKind],
        3 => [CampaignBattleRuntime.BunKind],
        _ => [BootsKind],
    };
}
