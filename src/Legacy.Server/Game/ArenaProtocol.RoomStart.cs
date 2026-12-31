using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The launch of a room that counted down with one team (<see cref="RoomStartTestingRule.AnyTeam"/>).</summary>
public static partial class ArenaProtocol
{
    private static bool RoomStartAnyTeam => ArenaRoomRegistry.RoomStart == RoomStartTestingRule.AnyTeam;

    /// <summary>The launch rules with the room's Forces when one team has no participant; any other launch keeps its rules.</summary>
    private static ArenaRules RoomStartRules(ArenaRoomRegistry.Room room, IReadOnlyList<ArenaParticipant> participants, ArenaRules rules)
    {
        // Universal Mock locks both armies to the room, whether one or both teams have players.
        if (room.Mode == PvpKind.Mock.RoomMode && UniversalMockBattles)
            return rules with { RoomForces = (room.OwnForce, room.EnemyForce) };
        if (ArenaMatch.EmptyTeamOf(participants) is not { } empty)
            return rules;
        var force = empty == 0 ? room.OwnForce : room.EnemyForce;
        if (force > MaximumRoomForce)
            return RoomForceRefused(room, empty, force, rules);
        if (force == 0)
        {
            ConsoleLog.Info($"Game: {KindOf(room).Name} room 0x{room.Id:X8} launches with no player in team {empty}; the room names " +
                $"no Force for it (configuration wire {ArenaWireCodec.OwnForceOffset + empty} is 0): the bootstrap keeps the other team's.");
            return rules;
        }
        ConsoleLog.Info($"Game: {KindOf(room).Name} room 0x{room.Id:X8} launches with no player in team {empty}: its Force in " +
            $"the bootstrap is the room's {force} (configuration wire {ArenaWireCodec.OwnForceOffset + empty}).");
        return rules with { RoomForces = (WithinRoomForce(room.OwnForce), WithinRoomForce(room.EnemyForce)) };
    }

    /// <summary>The largest room Force the bootstrap of an empty team takes.</summary>
    internal const byte MaximumRoomForce = 29;

    /// <summary>
    /// A room Force above <see cref="MaximumRoomForce"/> is no Force: 0, the value for which the bootstrap keeps the other team's.
    /// </summary>
    private static byte WithinRoomForce(byte force) => force > MaximumRoomForce ? (byte)0 : force;

    /// <summary>
    /// The empty team's room Force is above <see cref="MaximumRoomForce"/>: the launch goes on as for a room Force of 0, the bootstrap
    /// keeps the other team's Force, with one line that names the refused value.
    /// </summary>
    private static ArenaRules RoomForceRefused(ArenaRoomRegistry.Room room, int empty, byte force, ArenaRules rules)
    {
        ConsoleLog.Warning($"Game: {KindOf(room).Name} room 0x{room.Id:X8} launches with no player in team {empty}; the room's " +
            $"Force {force} (configuration wire {ArenaWireCodec.OwnForceOffset + empty}) is above {MaximumRoomForce} and is not " +
            "used: the bootstrap keeps the other team's.");
        return rules;
    }
}
