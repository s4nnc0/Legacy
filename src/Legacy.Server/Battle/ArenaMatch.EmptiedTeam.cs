using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static EmptiedTeamTestingRule _emptiedTeamRule = EmptiedTeamTestingRule.Wait;

    /// <summary>The rule of every match started afterwards (set once at start, in both roles).</summary>
    public static void UseEmptiedTeamRule(EmptiedTeamTestingRule rule) =>
        _emptiedTeamRule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.emptiedTeam must be wait or forfeit.");

    public static EmptiedTeamTestingRule EmptiedTeamRule => _emptiedTeamRule;

    private readonly EmptiedTeamTestingRule _emptiedTeam = _emptiedTeamRule;

    private bool EmptiedTeamForfeits => _emptiedTeam == EmptiedTeamTestingRule.Forfeit;

    /// <summary>A team whose participants are all gone is not present, whatever its COMs.</summary>
    private void DropEmptiedTeams(bool[] present)
    {
        for (var team = 0; team < present.Length; team++)
        {
            if (!present[team])
                continue;
            var had = false;
            var left = true;
            foreach (var participant in Participants)
            {
                if (participant.Team != team)
                    continue;
                had = true;
                if (!_gone[participant.Index])
                    left = false;
            }
            if (had && left)
                present[team] = false;
        }
    }

    /// <summary>The start line, or null under wait (no line).</summary>
    public static string? EmptiedTeamStartLine(EmptiedTeamTestingRule rule) => rule == EmptiedTeamTestingRule.Wait ? null :
        "Emptied team: forfeit (a team whose players have all left after the launch loses as \"the other team left\", even while " +
        "their COMs stand; a team empty since the launch is not touched).";
}
