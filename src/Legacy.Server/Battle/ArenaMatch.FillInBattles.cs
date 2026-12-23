using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The fill-ins of a Mock Battle (mode 0) and an Arena (mode 16) (<see cref="FillInBattlesTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static FillInBattlesTestingRule _fillInBattlesRule = FillInBattlesTestingRule.Melee;

    /// <summary>The rule of every match created afterwards (set once at start, in the town and in the Battle process).</summary>
    public static void UseFillInBattlesRule(FillInBattlesTestingRule rule) =>
        _fillInBattlesRule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.fillInBattles must be melee, alone or all.");

    public static FillInBattlesTestingRule FillInBattlesRule => _fillInBattlesRule;

    /// <summary>The rule this match was created under.</summary>
    private readonly FillInBattlesTestingRule _fillInBattles = _fillInBattlesRule;

    /// <summary>A Mock Battle or an Arena with the Confront world, under alone or all: its fill-ins are chosen here.</summary>
    private bool FillInBattlesCover =>
        _fillInBattles != FillInBattlesTestingRule.Melee && BattleLayoutRandomizer.UsesFieldFeatures(Rules) &&
        (Rules.Mode == PvpKind.Mock.BattleMode || Rules.Mode == ArenaBattleCodec.ArenaMode);

    /// <summary>
    /// The fill-ins of a Mock Battle or an Arena: launched with one team, every place that no participant takes, of both teams (alone and
    /// all).
    /// </summary>
    private FillInState? OtherBattleFillIns()
    {
        var name = Rules.Mode == ArenaBattleCodec.ArenaMode ? "Arena" : "Mock Confront";
        var empty = EmptySinceLaunch;
        string why;
        if (OnePlayerRefuses) return NoOnePlayerFillIns(name);
        var seats = empty is null && _fillInBattles == FillInBattlesTestingRule.Alone
            ? NoOtherBattleSeats(out why)
            : OtherBattleSeats(empty is not null, out why);
        var first = Participants.OrderBy(item => item.Index).FirstOrDefault();
        if (seats.Length == 0 || first is null)
        {
            AuthorityLine($"no fill-ins ({_fillInMode}, {name}, fillInBattles {_fillInBattles}): {(seats.Length == 0 ? why : "no participant")}.");
            return null;
        }
        var life = ArenaBattleProtocol.LifeOf(first.WeaponId);
        _fillIns = new FillInState(seats, life);
        ArmFillInCombat(_fillIns);
        AuthorityLine($"fill-ins ({_fillInMode}, {name}, " + (empty is { } team ? $"team {team} had no player at the launch" : "two teams") +
            $"): {string.Join(", ", seats.Select(place => $"p{place} {FillInOfficers.DefaultName(place)} team {place % 2} " +
                $"object {Objects[place].ObjectId} Life {life}"))} (world weapon {first.WeaponId} of p{first.Index}); client default " +
            (empty is { } none ? $"records; team {none}'s have no owner." : "records; each team's are its own players'."));
        return _fillIns;
    }

    /// <summary>Under alone, a battle that was not launched with one team: none, and why.</summary>
    private int[] NoOtherBattleSeats(out string why)
    {
        why = (EmptyTeamOf(Participants) is null ? "two teams" : "one team under roomStart bothTeams") +
            "; fillInBattles alone fills only a battle launched with one team (roomStart anyTeam)";
        return [];
    }

    /// <summary>
    /// The places 0..7 no participant takes, in index order; with <paramref name="oneTeam"/> false each team needs a player.
    /// </summary>
    private int[] OtherBattleSeats(bool oneTeam, out string why)
    {
        if (Objects.Count != ArenaBattleCodec.RoleCount)
        {
            why = $"{Objects.Count} player objects";
            return [];
        }
        var taken = new bool[ArenaBattleCodec.RoleCount];
        var teams = new bool[2];
        foreach (var participant in Participants)
        {
            if (participant.Index is < 0 or >= ArenaBattleCodec.RoleCount) continue;
            taken[participant.Index] = true;
            teams[participant.Team] = true;
        }
        if (!oneTeam && (!teams[0] || !teams[1]))
        {
            why = "a team has no player";
            return [];
        }
        var seats = new List<int>(ArenaBattleCodec.RoleCount);
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
            if (!taken[place] && Objects[place] is { Placeholder: false, ObjectId: <= FillInOfficers.MaximumObject })
                seats.Add(place);
        why = seats.Count == 0 ? "every place is a player's" : "";
        return seats.ToArray();
    }

    /// <summary>The start line of testing.fillInBattles, with what testing.fillIns and testing.roomStart leave of it.</summary>
    public static string FillInBattlesStartLine(FillInBattlesTestingRule rule, FillInTestingRule fillIns, RoomStartTestingRule roomStart) =>
        rule switch
        {
            FillInBattlesTestingRule.Alone =>
                "Fill-in battles: alone (a Mock Battle or an Arena launched with one team gets fill-ins at every empty place of both " +
                "teams, as a Melee Confront launched alone: event 32 at each population, the player's own team's owned by its " +
                "player under fillIns driven, the empty team's stand and no client reports a hit on them (no owner); " +
                "this replaces \"a Mock Battle or an Arena with one team has no AI officers\" of the Room start line; with two " +
                "teams none" + Needs(fillIns, roomStart) + ")",
            FillInBattlesTestingRule.All =>
                "Fill-in battles: all (a Mock Battle or an Arena gets fill-ins at every empty place of both teams, as a Melee " +
                "Confront: launched with one team as under alone, with a player in each team every team's places owned by its own " +
                "players under fillIns driven" + Needs(fillIns, roomStart) + ")",
            _ => "Fill-in battles: melee (fill-ins only in a Melee Confront; a Mock Battle or an Arena has none)",
        };

    private static string Needs(FillInTestingRule fillIns, RoomStartTestingRule roomStart) =>
        (fillIns == FillInTestingRule.Off ? "; fillIns is off, so no battle has fill-ins" : "") +
        (roomStart == RoomStartTestingRule.BothTeams ? "; roomStart is bothTeams, so no battle launches with one team" : "");
}
