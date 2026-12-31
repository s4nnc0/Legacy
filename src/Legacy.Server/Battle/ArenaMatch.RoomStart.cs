using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>A battle launched with one team (<see cref="RoomStartTestingRule.AnyTeam"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The rule this match was created under (testing.roomStart).</summary>
    private readonly RoomStartTestingRule _roomStart = ArenaRoomRegistry.RoomStart;

    /// <summary>Under anyTeam, the team with no participant since the launch; null for two teams or under bothTeams.</summary>
    private int? EmptySinceLaunch => _roomStart == RoomStartTestingRule.AnyTeam ? EmptyTeamOf(Participants) : null;

    /// <summary>The team with no participant when the other has one; null when both or neither have.</summary>
    internal static int? EmptyTeamOf(IReadOnlyList<ArenaParticipant> participants)
    {
        ArgumentNullException.ThrowIfNull(participants);
        var first = participants.Any(item => item.Team == 0);
        var second = participants.Any(item => item.Team == 1);
        return first == second ? null : first ? 1 : 0;
    }

    /// <summary>The empty team is present exactly when the team that played is.</summary>
    private void MirrorEmptyTeam(bool[] present)
    {
        if (EmptySinceLaunch is { } empty)
            present[empty] = present[1 - empty];
    }

    /// <summary>
    /// The Force of each team in the bootstrap: a team with no entry takes the room's (<see cref="ArenaRules.RoomForces"/>) when the room
    /// names one; any other team keeps the Force of its first player.
    /// </summary>
    internal static (byte First, byte Second) RoomForcesFor(ArenaRules rules, IReadOnlyList<ArenaBattleCodec.Entry> entries,
        byte first, byte second)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(entries);
        if (rules.RoomForces is not { } room)
            return (first, second);
        // The existing two-byte RoomForces link travels to a separate Battle process too.
        if (rules.Mode == PvpKind.Mock.BattleMode && ArenaProtocol.UniversalMockBattles &&
            room.First is > 0 and <= ArenaProtocol.MaximumRoomForce &&
            room.Second is > 0 and <= ArenaProtocol.MaximumRoomForce && room.First != room.Second)
            return room;
        return (entries.Any(entry => entry.Participant.Team == 0) || room.First == 0 ? first : room.First,
            entries.Any(entry => entry.Participant.Team == 1) || room.Second == 0 ? second : room.Second);
    }

    /// <summary>
    /// The fill-ins of a battle launched with one team (<see cref="FillIns"/> under the same rule): every place of a Melee Confront that no
    /// participant takes, of both teams.
    /// </summary>
    private FillInState? OneTeamFillIns()
    {
        var seats = OneTeamSeats(out var why);
        var first = Participants.OrderBy(item => item.Index).FirstOrDefault();
        if (seats.Length == 0 || first is null)
        {
            AuthorityLine($"no fill-ins ({_fillInMode}): {(seats.Length == 0 ? why : "no participant")}.");
            return null;
        }
        var life = ArenaBattleProtocol.LifeOf(first.WeaponId);
        _fillIns = new FillInState(seats, life);
        ArmFillInCombat(_fillIns);
        AuthorityLine($"fill-ins ({_fillInMode}, team {EmptySinceLaunch} had no player at the launch): " +
            $"{string.Join(", ", seats.Select(place => $"p{place} {FillInOfficers.DefaultName(place)} team {place % 2} " +
                $"object {Objects[place].ObjectId} Life {life}"))} (world weapon {first.WeaponId} of p{first.Index}); client " +
            $"default records; team {EmptySinceLaunch}'s have no owner.");
        return _fillIns;
    }

    /// <summary>
    /// The places 0..7 that no participant takes, in index order, when the battle is a Melee Confront (mode 1 with the Confront world).
    /// </summary>
    private int[] OneTeamSeats(out string why)
    {
        if (Rules.Mode != PvpKind.Melee.BattleMode || !ArenaBattleCodec.HasOfficerLife(Rules))
        {
            why = $"battle mode {Rules.Mode} variant {Rules.Variant} is not a Melee Confront";
            return [];
        }
        if (Objects.Count != ArenaBattleCodec.RoleCount)
        {
            why = $"{Objects.Count} player objects";
            return [];
        }
        var taken = new bool[ArenaBattleCodec.RoleCount];
        foreach (var participant in Participants)
            if (participant.Index is >= 0 and < ArenaBattleCodec.RoleCount)
                taken[participant.Index] = true;
        var seats = new List<int>(ArenaBattleCodec.RoleCount);
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
            if (!taken[place] && Objects[place] is { Placeholder: false, ObjectId: <= FillInOfficers.MaximumObject })
                seats.Add(place);
        why = seats.Count == 0 ? "every place is a player's" : "";
        return seats.ToArray();
    }
}
