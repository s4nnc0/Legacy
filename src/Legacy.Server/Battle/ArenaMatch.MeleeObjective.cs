using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>A battle with a Melee objective (<see cref="ArenaRules.Objective"/>, bootstrap wire 33).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The reason of the Confront's end on ten commander K.O.s (<see cref="PlayerDown"/> and the fill-ins').</summary>
    private const string TenCommandersReason = "ten commander K.O.s";

    private bool HasMeleeObjective => Rules.Objective is { } objective && objective != ArenaBattleCodec.ConfrontMeleeType;

    /// <summary>Under an objective the ten commander K.O.s of a Confront end nothing.</summary>
    private bool ObjectiveKeepsPlaying(string reason) => HasMeleeObjective && reason == TenCommandersReason;

    /// <summary>The Conditions line (command 67) and the opening line in the chat log (command 73 about the seat's own object).</summary>
    private void QueueObjectiveLines(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        var objective = Rules.Objective!.Value;
        var events = ArenaBattleCodec.ConditionsLine(new ArenaBattleCodec.Events(), MeleeObjectiveWire.ConditionsRow(objective));
        if (MeleeObjectiveWire.OpeningRow(objective) is > 0 and var opening && Find(participant) is { } player)
            MeleeObjectiveWire.OpeningLine(events, opening, player.Spawn.ObjectId);
        Queue(outbound, participant, events);
    }

    private void LogObjectiveLines(int participant)
    {
        var objective = Rules.Objective!.Value;
        AuthorityLine($"p{participant} Conditions line: event 22 command 67 (table 33 #{MeleeObjectiveWire.ConditionsRow(objective)}, " +
            $"{MeleeObjectives.NameOf(objective)}), command 73 (#{MeleeObjectiveWire.OpeningRow(objective)}); Judgment " +
            $"{MeleeObjectives.JudgmentName(Rules.Judgment ?? 0)}.");
    }

    /// <summary>The teams' K.O. sums.</summary>
    private int[] TeamKnockouts()
    {
        var knockouts = new int[2];
        foreach (var participant in Participants)
            knockouts[participant.Team] += _knockouts[participant.Index];
        return knockouts;
    }

    /// <summary>
    /// At the time limit under an objective the room's Judgment alone decides (<see cref="Judged"/>: 0 the teams' K.O.s, 2 the commander
    /// scores, 3 a draw); null for a Confront.
    /// </summary>
    private ArenaOutcomeCode? ObjectiveTimeOut()
    {
        if (!HasMeleeObjective)
            return null;
        var judgment = Rules.Judgment ?? MeleeObjectives.JudgmentKnockouts;
        var knockouts = TeamKnockouts();
        var code = Judged(judgment, _teamScore, knockouts);
        AuthorityLine($"{MeleeObjectives.NameOf(Rules.Objective!.Value)} time-out: Judgment {MeleeObjectives.JudgmentName(judgment)}, " +
            $"K.O.s {knockouts[0]} - {knockouts[1]}, commanders {_teamScore[0]} - {_teamScore[1]}: 64:02 code {(byte)code}.");
        return code;
    }

    /// <summary>
    /// Every tick under an objective: Defeat 2,000 / 3,000 ends when a team's K.O. sum reaches the number (both in the same tick: the
    /// higher sum, an equal one a draw).
    /// </summary>
    private void ObjectiveTick(Dictionary<long, List<byte[]>> outbound)
    {
        if (Outcome is not null || Rules.Objective is not (MeleeObjectives.Defeat2000 or MeleeObjectives.Defeat3000))
            return;
        var goal = Rules.Objective == MeleeObjectives.Defeat2000 ? 2000 : 3000;
        var knockouts = TeamKnockouts();
        if (knockouts[0] < goal && knockouts[1] < goal)
            return;
        var code = knockouts[0] > knockouts[1] ? ArenaOutcomeCode.FirstTeamWins :
            knockouts[1] > knockouts[0] ? ArenaOutcomeCode.SecondTeamWins : ArenaOutcomeCode.Draw;
        AuthorityLine($"Defeat {goal:N0}: team 0 {knockouts[0]} K.O.s - team 1 {knockouts[1]}: 64:02 code {(byte)code}.");
        Finish(code, outbound, $"{goal:N0} K.O.s");
    }

    /// <summary>After a base fell under Suppress Enemy (0) or Suppress All (3).</summary>
    private void AfterObjectiveCapture(ArenaNpcField.BaseCapture capture, Dictionary<long, List<byte[]>> outbound)
    {
        if (Outcome is not null || Rules.Objective is not (MeleeObjectives.SuppressEnemy or MeleeObjectives.SuppressAll))
            return;
        var position = -1;
        for (var at = 0; at < Rules.Bases.Count; at++)
            if (Rules.Bases[at].Index == capture.Index)
                position = at;
        if (position < 0 || Counted(Rules.Bases[position]) is false || capture.Owner is not (1 or 2))
            return;
        var team = capture.Owner - 1;
        var enemy = (byte)(team == 0 ? 2 : 1);
        var counted = Enumerable.Range(0, Rules.Bases.Count).Where(at => Counted(Rules.Bases[at])).ToArray();
        bool won;
        if (Rules.Objective == MeleeObjectives.SuppressEnemy)
            won = counted.Any(at => Rules.Bases[at].Owner == enemy) && counted.All(at => _npcs.OwnerOf(at) != enemy);
        else
            won = counted.All(at => _npcs.OwnerOf(at) == capture.Owner);
        if (!won)
            return;
        AuthorityLine($"{MeleeObjectives.NameOf(Rules.Objective!.Value)}: team {team} holds " +
            (Rules.Objective == MeleeObjectives.SuppressEnemy ? "every enemy base" : "every base") +
            $" ({string.Join(", ", counted.Select(at => $"b{Rules.Bases[at].Index} {_npcs.OwnerOf(at)}"))}).");
        Finish(team == 0 ? ArenaOutcomeCode.FirstTeamWins : ArenaOutcomeCode.SecondTeamWins, outbound,
            Rules.Objective == MeleeObjectives.SuppressEnemy ? "every enemy base captured" : "every base captured");
    }

    private static bool Counted(CampaignMeleeBase item) => !item.IsSupply && !item.IsFake;

    /// <summary>A participant's K.O.</summary>
    internal void AddKnockouts(int participant, int count)
    {
        lock (_gate) _knockouts[participant] += count;
    }
}
