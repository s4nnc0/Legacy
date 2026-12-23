using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The prefix of the line each Results row of a Melee-family battle writes under testing.battleRewards retail.</summary>
    public const string MeleeRewardsPrefix = "Melee rewards: ";

    /// <summary>Whether the participant has a row in the receipt (the filter of <see cref="FinishTold"/>).</summary>
    private bool HasReceiptRow(int index) => !_gone[index] || _seats[index] is not null;

    /// <summary>Under the match lock: the Honor of every role for <paramref name="code"/>; queues one line per Results row.</summary>
    private int[] MeleeRewardHonor(ArenaOutcomeCode code)
    {
        var honor = new int[ArenaBattleCodec.RoleCount];
        Span<int> humans = stackalloc int[2];
        foreach (var participant in Participants)
            if (participant.Index is >= 0 and < ArenaBattleCodec.RoleCount && HasReceiptRow(participant.Index))
                humans[participant.Team]++;
        var objective = MeleeReward.ObjectiveOf(Rules.Objective);
        var draw = code == ArenaOutcomeCode.Draw;
        for (var team = 0; team < 2; team++)
        {
            var members = Participants.Where(item => item.Team == team && item.Index is >= 0 and < ArenaBattleCodec.RoleCount).ToArray();
            var places = MeleeReward.Places(members.Select(item =>
                new MeleeReward.Standing(_commanders[item.Index], _knockouts[item.Index], _withdrawals[item.Index])).ToArray(),
                members.Select(item => HasReceiptRow(item.Index)).ToArray());
            var victory = IsWin(code, team);
            var (a, b) = (humans[team], humans[1 - team]);
            for (var row = 0; row < members.Length; row++)
            {
                var index = members[row].Index;
                var receipted = HasReceiptRow(index);
                honor[index] = receipted ? MeleeReward.Of(victory, a, b, places[row]) : 0;
                MeleeRewardLine($"{MeleeRewardsPrefix}match={Id} seat={index} team={team} a={a} b={b} place={places[row]} " +
                    $"rank56={MeleeReward.Rank(places[row])} honor={honor[index]} objective={objective} " +
                    $"tier={Tier} outcome={(victory ? "win" : draw ? "draw" : "loss")}");
            }
        }
        return honor;
    }

    /// <summary>A line for the log after the match lock (the queue of <see cref="TakeAuthorityLines"/>), at most eight a match.</summary>
    private void MeleeRewardLine(string line) => _authorityLines.Add(line);
}
