using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>The countdown barrier of a room (<see cref="RoomStartTestingRule"/>).</summary>
public static partial class ArenaRoomRegistry
{
    private static volatile RoomStartTestingRule _roomStart = RoomStartTestingRule.BothTeams;

    /// <summary>When a room starts its countdown (testing.roomStart); every match created afterwards reads it too.</summary>
    public static RoomStartTestingRule RoomStart => _roomStart;

    /// <summary>Whether the barrier is <see cref="RoomStartTestingRule.AnyTeam"/>'s.</summary>
    private static bool AnyTeamRule => _roomStart == RoomStartTestingRule.AnyTeam;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void UseRoomStart(RoomStartTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.roomStart must be bothTeams or anyTeam.");
        _roomStart = rule;
    }

    public static string RoomStartStartLine(RoomStartTestingRule rule, FillInTestingRule fillIns, FillInCombatTestingRule fillInCombat) =>
        rule == RoomStartTestingRule.AnyTeam
            ? "Room start: anyTeam (an Arena, Melee or Mock Battle room counts down when every player in it is in the room scene " +
              "and ready, one team or two; a team that had no player at the launch never loses by 'the other team left', the " +
              "battle runs to its time limit and testing.timeOutJudgment judges it; when every player is gone it ends with no " +
              "result, unless disconnects stand and emptyMatch continue keep its COMs playing; the empty team's Force in the " +
              "bootstrap is the room's; " +
              (fillIns == FillInTestingRule.Off
                  ? "fillIns is off: a team alone in a Melee has no AI officers to defeat, the battle ends by time"
                  : $"in a Melee Confront the empty places get fill-ins ({fillIns}), the empty team's stand (no player owns them); " +
                    (fillInCombat == FillInCombatTestingRule.On
                        ? "each falls to ten hits, ten commander K.O.s win"
                        : "fillInCombat is off: they cannot be defeated, the battle ends by time")) +
              "; a Mock Battle or an Arena with one team has no AI officers: it ends by time)"
            : "Room start: bothTeams (a room counts down only with a player in each team, every one in the room scene and ready)";

    /// <summary>Under <see cref="RoomStartTestingRule.AnyTeam"/>, inside the registry lock and after the prune.</summary>
    private static bool AnyTeamMayStart(Room room, List<Member> members) =>
        room.Phase == RoomPhase.Open && Rooms.ContainsKey(room.Id) && members.Count > 0 &&
        members.All(item => item.Ready && item.Phase == MemberPhase.Described);
}
