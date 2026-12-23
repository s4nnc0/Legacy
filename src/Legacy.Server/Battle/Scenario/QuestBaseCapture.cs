namespace Legacy.Server.Battle.Scenario;

internal static class QuestBaseCapture
{
    /// <summary>What the rule of a type counts.</summary>
    internal enum Counts : byte { Nothing, KeyUnits, Troops, Structures }

    /// <summary>
    /// The rule of base type <see cref="Type"/>: what falls toward the capture, how many, and whether its squads come back meanwhile.
    /// </summary>
    internal sealed record Rule(byte Type, Counts Kind, CampaignUnitRole Key, int Quota, bool SquadsReturn)
    {
        /// <summary>Whether a fallen body of a garrison unit of <paramref name="role"/> counts toward this base's fall.</summary>
        internal bool Counts(CampaignUnitRole role) => Kind switch
        {
            QuestBaseCapture.Counts.Troops => role == CampaignUnitRole.Soldier,
            QuestBaseCapture.Counts.KeyUnits => role == Key,
            _ => false,
        };

        /// <summary>Whether <paramref name="fallen"/> counted falls take the base.</summary>
        internal bool Falls(int fallen) => Kind != QuestBaseCapture.Counts.Nothing && Quota > 0 && fallen >= Quota;

        /// <summary>The arrows of the base's meter (event 17, 0..8) after <paramref name="fallen"/> counted falls.</summary>
        internal byte Meter(int fallen) => Kind switch
        {
            QuestBaseCapture.Counts.Troops => BaseCaptureMeter.AfterTroops(fallen, Quota),
            QuestBaseCapture.Counts.KeyUnits => BaseCaptureMeter.AfterKeyUnits(Type, fallen),
            // The towers down (QuestMissionRuntime.CourtyardTowers.cs): 2, 4, 6 for four.
            QuestBaseCapture.Counts.Structures => BaseCaptureMeter.AfterKeyUnits(Type, fallen),
            _ => 0,
        };
    }

    /// <summary>The seven rows, by type.</summary>
    internal static IReadOnlyList<Rule> Rules { get; } =
    [
        new(0, Counts.Nothing, CampaignUnitRole.Field, 0, false),
        new(1, Counts.KeyUnits, CampaignUnitRole.Captain, BaseCaptureMeter.KeyUnitsOf(1), false),
        new(2, Counts.Troops, CampaignUnitRole.Soldier, CampaignBattleRuntime.TroopQuota, true),
        new(3, Counts.Structures, CampaignUnitRole.TowerGuard, BaseCaptureMeter.KeyUnitsOf(3), false),
        new(4, Counts.KeyUnits, CampaignUnitRole.Officer, BaseCaptureMeter.KeyUnitsOf(4), false),
        new(5, Counts.KeyUnits, CampaignUnitRole.SupplyOfficer, BaseCaptureMeter.KeyUnitsOf(5), false),
        new(6, Counts.KeyUnits, CampaignUnitRole.Juggernaut, BaseCaptureMeter.KeyUnitsOf(6), false),
    ];

    /// <summary>The rule of <paramref name="type"/>; false outside 0..6.</summary>
    internal static bool TryOf(byte type, out Rule rule)
    {
        rule = type < Rules.Count ? Rules[type] : null!;
        return rule is not null;
    }

    internal static CampaignUnitRole RoleOf(byte type, int member) => CampaignGarrisons.RoleOf(type, member);
}
