using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>
/// Members that leave a room without their own 080D (<see cref="RoomLeaveTestingRule"/>): a closed Game connection found by the prune, or
/// the same connection or character taken into another room by 0803/0805.
/// </summary>
public static partial class ArenaRoomRegistry
{
    /// <summary>Rooms kept between two sweeps; more than the rooms that ~500 players can hold.</summary>
    public const int MaximumDepartedRooms = 4096;

    private static readonly HashSet<Room> Departed = [];
    private static volatile RoomLeaveTestingRule _roomLeave = RoomLeaveTestingRule.Prune;
    private static long _departuresDropped;

    public static RoomLeaveTestingRule RoomLeave => _roomLeave;

    public static void UseRoomLeave(RoomLeaveTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.roomLeave {rule} is not a rule.");
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            _roomLeave = rule;
            Departed.Clear();
        }
    }

    /// <summary>True while the room is the registered room of its id (no prune).</summary>
    public static bool IsRegistered(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms)) return Rooms.TryGetValue(room.Id, out var current) && ReferenceEquals(current, room);
    }

    private static void DropLocked(Room room, Predicate<Member> leaving, bool resetCountdown)
    {
        if (room.MemberList.RemoveAll(leaving) > 0)
        {
            if (resetCountdown && room.Phase == RoomPhase.Countdown)
            {
                room.Phase = RoomPhase.Open;
                room.Generation = NextGeneration();
            }
            DepartedLocked(room);
        }
        if (room.MemberList.Count == 0) Rooms.Remove(room.Id);
    }

    private static void DepartedLocked(Room room)
    {
        if (_roomLeave != RoomLeaveTestingRule.Push) return;
        if (room.Phase == RoomPhase.Countdown)
        {
            room.Phase = RoomPhase.Open;
            room.Generation = NextGeneration();
        }
        if (Departed.Count < MaximumDepartedRooms) Departed.Add(room);
        else Interlocked.Increment(ref _departuresDropped);
    }

    /// <summary>
    /// The sweep of <see cref="RoomLeaveTestingRule.Push"/>: prunes closed connections, then hands back, once, every room that lost a
    /// member since the last sweep and still has players.
    /// </summary>
    internal static IReadOnlyList<Room> SweepDepartures()
    {
        if (_roomLeave != RoomLeaveTestingRule.Push) return [];
        var pruned = PruneFirst();
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            if (Departed.Count == 0) return [];
            var rooms = new List<Room>(Departed.Count);
            foreach (var room in Departed)
                if (room.MemberList.Count > 0 && Rooms.TryGetValue(room.Id, out var current) && ReferenceEquals(current, room))
                    rooms.Add(room);
            Departed.Clear();
            rooms.Sort((left, right) => left.Id.CompareTo(right.Id));
            return rooms;
        }
    }
}
