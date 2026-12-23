using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The Honor of the match under testing.supportEffects table (<see cref="SupportEffects"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The rule this match was created under.</summary>
    private readonly SupportEffectsTestingRule _supportEffects = SupportEffects.Rule;

    private bool SupportTableOn => (_supportEffects & SupportEffectsTestingRule.Table) != 0;

    /// <summary>Under the match lock: the Honor before the support item's factor, by the table when the match has it.</summary>
    private int SupportBase(ArenaOutcomeCode code, ArenaParticipant participant) =>
        SupportTableOn ? RewardHonor(code, participant) : HonorOf(code, participant.Team);

    /// <summary>Under the match lock and table: the participant's Honor with the factor, 0..255, the same at every call.</summary>
    private int SupportTableHonor(ArenaOutcomeCode code, ArenaParticipant participant)
    {
        var honor = SupportBase(code, participant);
        return BattleReward.Wire((_serverItems & ServerItemTestingRule.Honor) == 0
            ? honor
            : BattleSupportItems.Honor(honor, participant.Loadout?.SupportItemId ?? 0));
    }
}
