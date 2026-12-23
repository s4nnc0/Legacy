using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static FillInDriversTestingRule _fillInDriversRule = FillInDriversTestingRule.Team;

    /// <summary>The rule of every match created afterwards (set once at start, in the town and in the Battle process).</summary>
    public static void UseFillInDriversRule(FillInDriversTestingRule rule) =>
        _fillInDriversRule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.fillInDrivers must be team or emptyTeam.");

    public static FillInDriversTestingRule FillInDriversRule => _fillInDriversRule;

    /// <summary>The rule this match was created under.</summary>
    private readonly FillInDriversTestingRule _fillInDrivers = _fillInDriversRule;

    /// <summary>Under emptyTeam, a place of the team that had no participant at the launch.</summary>
    private bool EmptyTeamDrives(int place) =>
        _fillInDrivers == FillInDriversTestingRule.EmptyTeam && EmptySinceLaunch is { } empty && place % 2 == empty;

    /// <summary>
    /// The owner of a place of the empty team: a player of the other team who may own a place, the living before the fallen, then the
    /// lowest index; none when there is none.
    /// </summary>
    private int EmptyTeamDriver(FillInState state, int place)
    {
        var fallen = NoFillInDriver;
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (participant % 2 == place % 2 || !state.Eligible[participant])
                continue;
            if (!_down[participant])
                return participant;
            if (fallen < 0)
                fallen = participant;
        }
        return fallen;
    }

    /// <summary>The start line of testing.fillInDrivers under emptyTeam (none under team), with what the other rules leave of it.</summary>
    public static string? FillInDriversStartLine(FillInDriversTestingRule rule, FillInTestingRule fillIns, RoomStartTestingRule roomStart,
        FillInCombatTestingRule combat) =>
        rule != FillInDriversTestingRule.EmptyTeam
            ? null
            : "Fill-in drivers: emptyTeam (in a battle launched with one team the fill-ins of the team with no player are owned by a " +
              "living player of the other team, as its own team's are: event 31 for their roles and then 43 to its client " +
              ", which thinks for them and reports the hits between them and the players; such a " +
              "fill-in falls to its owner's hits, its fall is that player's K.O. and, with no human on its team, a commander K.O. " +
              ", and it comes back after the revive wait, owned again; a team that loses its players later and a battle " +
              "of two teams are unchanged" +
              (fillIns != FillInTestingRule.Driven ? "; fillIns is not driven, so no fill-in has an owner" : "") +
              (roomStart == RoomStartTestingRule.BothTeams ? "; roomStart is bothTeams, so no battle launches with one team" : "") +
              (combat != FillInCombatTestingRule.On ? "; fillInCombat is off, so a hit on a fill-in changes nothing" : "") + ").";
}
