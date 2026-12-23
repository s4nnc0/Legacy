using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static partial class ArenaProtocol
{
    /// <summary>
    /// The 080D path (<see cref="PushRoom"/>) for a departure the sweep found: 6D03 kind 2 and the 6D04 of both teams to every described
    /// player.
    /// </summary>
    internal static void PushDeparture(ArenaRoomRegistry.Room room, IGameRepository repository) =>
        PushRoom(room, 0, ArenaWireCodec.RoomLeft, repository, room.Phase == ArenaRoomRegistry.RoomPhase.Countdown);

    /// <summary>A departure that leaves both teams with players, every one described and ready, meets the launch barrier again.</summary>
    internal static void PushDepartureOrCountdown(ArenaRoomRegistry.Room room, IGameRepository repository)
    {
        var restarted = ArenaRoomRegistry.TryBeginCountdown(room, out var generation);
        PushDeparture(room, repository);
        if (!restarted) return;
        ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} " +
            (room.ForcedPreparationStart ? "preparation time expired; launch in " : "every player left is ready; launch in ") +
            $"{FirstBattleWireCodec.LaunchDelaySeconds} s.");
        ScheduleLaunch(room, generation, repository);
    }

    /// <summary>One timed room reached its shared deadline.</summary>
    internal static void StartExpiredPreparation(ArenaRoomRegistry.Room room, IGameRepository repository)
    {
        if (!ArenaRoomRegistry.PreparationExpired(room) ||
            !ArenaRoomRegistry.TryBeginCountdown(room, out var generation)) return;
        ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} preparation time expired; automatic start in " +
            $"{FirstBattleWireCodec.LaunchDelaySeconds} s.");
        PushReady(room, 0, ArenaWireCodec.CountdownTimer, true);
        ScheduleLaunch(room, generation, repository);
    }

    /// <summary>A launch whose generation is gone.</summary>
    private static void AfterStaleLaunch(ArenaRoomRegistry.Room room)
    {
        if (ArenaRoomRegistry.RoomLeave == RoomLeaveTestingRule.Push && room.Phase == ArenaRoomRegistry.RoomPhase.Open &&
            ArenaRoomRegistry.IsRegistered(room))
            PushReady(room, 0, ArenaRoomRegistry.PreparationTimer(room), false);
    }

    internal static ArenaMatch? LaunchOrReopen(ArenaRoomRegistry.Room room, long generation, IGameRepository repository)
    {
        try
        {
            return Launch(room, generation, repository);
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game: Arena room 0x{room.Id:X8} launch failed: {exception.Message}");
            ReopenAfterFault(room);
            return null;
        }
    }

    /// <summary>A launch that threw: the room waits again, every player not ready; under Push its players get 6D04 waiting.</summary>
    internal static void ReopenAfterFault(ArenaRoomRegistry.Room room)
    {
        ArenaRoomRegistry.Reopen(room);
        AfterStaleLaunch(room);
    }
}
