using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The Honor of the match under testing.battleRewards retail (<see cref="BattleReward"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The rule this match was created under.</summary>
    private readonly BattleRewardsTestingRule _battleRewards = BattleReward.Rule;

    private int[]? _rewardHonor;
    private ArenaOutcomeCode _rewardFor;

    private bool BattleRewardsOn => _battleRewards == BattleRewardsTestingRule.Retail;

    /// <summary>Under the match lock.</summary>
    private int RewardHonor(ArenaOutcomeCode code, ArenaParticipant participant)
    {
        if (_rewardHonor is null || _rewardFor != code)
        {
            // A Melee-family battle (battle mode 1): the cell of the players with a receipt row and the place (ArenaMatch.MeleeRewards.cs).
            var honor = Rules.Mode == PvpKind.Melee.BattleMode ? MeleeRewardHonor(code) : new int[ArenaBattleCodec.RoleCount];
            if (Rules.Mode != PvpKind.Melee.BattleMode)
                foreach (var item in Participants)
                    if (item.Index is >= 0 and < ArenaBattleCodec.RoleCount)
                        honor[item.Index] = ArenaRowWithoutReceipt(item.Index) ? 0 : BattleReward.Honor(Rules.Mode, Tier, IsWin(code, item.Team));
            (_rewardHonor, _rewardFor) = (honor, code);
        }
        return participant.Index is >= 0 and < ArenaBattleCodec.RoleCount ? _rewardHonor[participant.Index] : 0;
    }

    /// <summary>An Arena (battle mode 16) participant without a receipt row (a seat that never reached the battle).</summary>
    private bool ArenaRowWithoutReceipt(int index) => Rules.Mode == PvpKind.Arena.BattleMode && !HasReceiptRow(index);
}
