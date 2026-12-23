using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static TimeOutJudgmentTestingRule _timeOutJudgmentRule = TimeOutJudgmentTestingRule.Knockouts;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseTimeOutJudgmentRule(TimeOutJudgmentTestingRule rule) => _timeOutJudgmentRule = rule;

    public static TimeOutJudgmentTestingRule TimeOutJudgmentRule => _timeOutJudgmentRule;

    private readonly TimeOutJudgmentTestingRule _timeOutJudgment = _timeOutJudgmentRule;

    /// <summary>The 64:02 code of a time-out decided by the Judgment alone: 0 K.O.s by the teams' K.O.</summary>
    public static ArenaOutcomeCode Judged(byte judgment, IReadOnlyList<int> commanders, IReadOnlyList<int> knockouts)
    {
        var (first, second) = judgment switch
        {
            0 => (knockouts[0], knockouts[1]),
            3 => (0, 0),
            _ => (commanders[0], commanders[1]),
        };
        return first > second ? ArenaOutcomeCode.FirstTeamScore : first < second ? ArenaOutcomeCode.SecondTeamScore : ArenaOutcomeCode.Draw;
    }

    /// <summary>Under judgment, the time-out's code by the Judgment the bootstrap sent (Commander K.O.s).</summary>
    private ArenaOutcomeCode? JudgedTimeOut()
    {
        if (_timeOutJudgment == TimeOutJudgmentTestingRule.Lobby)
            return LobbyJudgedTimeOut();
        if (_timeOutJudgment != TimeOutJudgmentTestingRule.Judgment)
            return null;
        var knockouts = new int[2];
        foreach (var participant in Participants)
            knockouts[participant.Team] += _knockouts[participant.Index];
        var code = Judged(ArenaWireCodec.JudgmentCommanderKnockouts, _teamScore, knockouts);
        AuthorityLine($"time-out judgment: Commander K.O.s {_teamScore[0]} - {_teamScore[1]} (K.O.s {knockouts[0]} - " +
            $"{knockouts[1]} not counted): 64:02 code {(byte)code}.");
        return code;
    }
}
