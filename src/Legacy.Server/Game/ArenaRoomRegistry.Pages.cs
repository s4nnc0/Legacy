using System.Buffers;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static partial class ArenaRoomRegistry
{
    private static readonly Dictionary<long, List<Room>> MemberRooms = [];
    private static volatile bool _indexed;

    public static RoomPagesTestingRule RoomPages => _indexed ? RoomPagesTestingRule.Indexed : RoomPagesTestingRule.Legacy;

    public static void UseRoomPages(RoomPagesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.roomPages {rule} is not a rule.");
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            _indexed = rule == RoomPagesTestingRule.Indexed;
            RebuildIndexLocked();
        }
    }

    /// <summary>Under Indexed, prunes outside the lock and returns true; the caller then skips <see cref="PruneLocked"/>.</summary>
    private static bool PruneFirst()
    {
        if (!_indexed) return false;
        PruneOutside();
        return true;
    }

    /// <summary><see cref="PruneLocked"/> in three steps.</summary>
    private static void PruneOutside()
    {
        long[] connections;
        var count = 0;
        var emptyRoom = false;
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            foreach (var room in Rooms.Values)
            {
                if (room.Phase == RoomPhase.Launched) continue;
                count += room.MemberList.Count;
                emptyRoom |= room.MemberList.Count == 0;
            }
            if (count == 0 && !emptyRoom) return;
            connections = ArrayPool<long>.Shared.Rent(Math.Max(count, 1));
            var next = 0;
            foreach (var room in Rooms.Values)
            {
                if (room.Phase == RoomPhase.Launched) continue;
                foreach (var member in room.MemberList) connections[next++] = member.ConnectionId;
            }
        }
        HashSet<long>? closed = null;
        try
        {
            for (var index = 0; index < count; index++)
                if (!Connected(connections[index]))
                    (closed ??= []).Add(connections[index]);
        }
        finally
        {
            ArrayPool<long>.Shared.Return(connections);
        }
        if (closed is null && !emptyRoom) return;
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            foreach (var room in Rooms.Values.ToArray())
            {
                if (room.Phase == RoomPhase.Launched) continue;
                DropLocked(room, member => closed is not null && closed.Contains(member.ConnectionId), resetCountdown: true);
            }
        }
    }

    /// <summary>
    /// The rooms of one 0809 page in the order of its ids, those still registered with the room mode: one prune for the page instead of one
    /// per id (<see cref="TryGet"/>).
    /// </summary>
    public static IReadOnlyList<Room> PageRooms(IReadOnlyList<int> ids, byte mode)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var pruned = PruneFirst();
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            var rooms = new List<Room>(ids.Count);
            foreach (var id in ids)
                if (Rooms.TryGetValue(id, out var room) && room.Mode == mode)
                    rooms.Add(room);
            return rooms;
        }
    }

    /// <summary>
    /// For each filter, what <c>Members(OpenRoomIds(filter))</c> gives: the open rooms it sees (the 160 lowest ids) and their players,
    /// after one prune for all of them.
    /// </summary>
    public static IReadOnlyList<(ushort Rooms, ushort Players)> OpenMembers(IReadOnlyList<Func<Room, bool>> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        var pruned = PruneFirst();
        using (Diagnostics.LockProbe.Hold(Gate, Diagnostics.LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            var counts = new (ushort Rooms, ushort Players)[filters.Count];
            for (var index = 0; index < filters.Count; index++)
            {
                var visible = filters[index];
                var rooms = Rooms.Values.Where(room => room.Phase == RoomPhase.Open && visible(room))
                    .OrderBy(room => room.Id).Take(ArenaWireCodec.MaximumCachedRoomIds).ToArray();
                counts[index] = ((ushort)Math.Min(rooms.Length, ushort.MaxValue),
                    (ushort)Math.Min(rooms.Sum(room => room.MemberList.Count), ushort.MaxValue));
            }
            return counts;
        }
    }

    /// <summary>Records that the connection's member was put in this room (0803 and 0805 are the only ways in).</summary>
    private static void IndexLocked(long connectionId, Room room)
    {
        if (!_indexed) return;
        // Connections that never come back are dropped by lookups; a rebuild keeps their count within a bound of the rooms' places.
        if (MemberRooms.Count > 2 * Rooms.Count * ArenaWireCodec.TeamCount * ArenaWireCodec.TeamCapacity + 64)
            RebuildIndexLocked();
        if (!MemberRooms.TryGetValue(connectionId, out var rooms))
            MemberRooms[connectionId] = rooms = new List<Room>(1);
        rooms.RemoveAll(candidate => !HoldsLocked(candidate, connectionId));
        if (!rooms.Contains(room)) rooms.Add(room);
    }

    /// <summary>The room is the registered one of its id and has a member on this connection.</summary>
    private static bool HoldsLocked(Room room, long connectionId) =>
        Rooms.TryGetValue(room.Id, out var registered) && ReferenceEquals(registered, room) &&
        room.MemberList.Exists(member => member.ConnectionId == connectionId);

    private static void RebuildIndexLocked()
    {
        MemberRooms.Clear();
        if (!_indexed) return;
        foreach (var room in Rooms.Values)
            foreach (var member in room.MemberList)
            {
                if (!MemberRooms.TryGetValue(member.ConnectionId, out var rooms))
                    MemberRooms[member.ConnectionId] = rooms = new List<Room>(1);
                if (!rooms.Contains(room)) rooms.Add(room);
            }
    }

    /// <summary>
    /// <see cref="TryFind"/> through the index: true or false when at most one registered room holds the connection (the answer of the
    /// scan, which would find only that room).
    /// </summary>
    private static bool? FindIndexedLocked(GameSessionContext session, out Room room, out Member member)
    {
        room = null!;
        member = null!;
        if (!_indexed) return null;
        if (!MemberRooms.TryGetValue(session.ConnectionId, out var rooms)) return false;
        Room? only = null;
        Member? found = null;
        var holders = 0;
        for (var index = rooms.Count - 1; index >= 0; index--)
        {
            var candidate = rooms[index];
            var holder = Rooms.TryGetValue(candidate.Id, out var registered) && ReferenceEquals(registered, candidate)
                ? candidate.MemberList.FirstOrDefault(item => item.ConnectionId == session.ConnectionId)
                : null;
            if (holder is null)
            {
                rooms.RemoveAt(index);
                continue;
            }
            holders++;
            only = candidate;
            found = holder;
        }
        if (rooms.Count == 0) MemberRooms.Remove(session.ConnectionId);
        if (holders > 1) return null;
        if (only is null || found is null || found.Account != session.AccountId || found.Character != session.CharacterId)
            return false;
        room = only;
        member = found;
        return true;
    }
}
