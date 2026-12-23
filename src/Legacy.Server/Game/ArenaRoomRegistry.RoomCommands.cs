using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static partial class ArenaRoomRegistry
{
    public sealed partial class Member
    {
        /// <summary>When this member last removed a player (<see cref="RoomCommands.Clock"/>); null before the first.</summary>
        internal long? RemovedAt;
    }

    /// <summary>What became of a 0812.</summary>
    internal enum RemoveOutcome
    {
        /// <summary>The player left the room.</summary>
        Removed,

        /// <summary>The asker is in no room or not in the room scene, or no longer in the room it was found in.</summary>
        NoRoom,

        /// <summary>The request names another room.</summary>
        OtherRoom,

        /// <summary>The room has launched.</summary>
        Launched,

        /// <summary>The asker is not in the first row of its team, or its own room scene is not described.</summary>
        NotLeader,

        /// <summary>No other described player of the asker's team has the id.</summary>
        NoTarget,

        /// <summary>The town the player came from is not in the world.</summary>
        NoTown,

        /// <summary>The asker removed another player less than <see cref="RoomCommands.RemovalMilliseconds"/> ago.</summary>
        TooSoon,
    }

    /// <summary>The way back of a player who was removed: the town of its 0805 and its place there.</summary>
    internal sealed class Removal(GameSessionContext session, Room room, Scene town, SceneSpawn spawn)
    {
        private const int Waiting = 0, Returned = 1, SentBack = 2, Staged = 3;

        private int _state;

        public GameSessionContext Session { get; } = session;
        public int Account { get; } = session.AccountId;
        public int Character { get; } = session.CharacterId;
        public Room Room { get; } = room;
        public Scene Town { get; } = town;
        public SceneSpawn Spawn { get; } = spawn;

        /// <summary>True until the player or the server used the way back.</summary>
        public bool Open => Volatile.Read(ref _state) == Waiting;

        /// <summary>The player's own 080D takes it, or the record is dropped; true once.</summary>
        public bool TryReturn() => Interlocked.CompareExchange(ref _state, Returned, Waiting) == Waiting;

        /// <summary>The server takes it: its 680B follows; true once.</summary>
        public bool TrySendBack() => Interlocked.CompareExchange(ref _state, SentBack, Waiting) == Waiting;

        /// <summary>The first packet of the connection after <see cref="TrySendBack"/> stages the town; true once.</summary>
        public bool TryStage() => Interlocked.CompareExchange(ref _state, Staged, SentBack) == SentBack;
    }

    /// <summary>At most one per connection; it ends with its connection.</summary>
    private static readonly ConditionalWeakTable<GameSessionContext, Removal> Removals = new();

    /// <summary>The row of its team a member is written in (0..3), of a room's members in the order they came.</summary>
    internal static int RowOf(IReadOnlyList<Member> members, Member member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (!RoomCommands.On) return member.Slot;
        ArgumentNullException.ThrowIfNull(members);
        var row = 0;
        foreach (var other in members)
        {
            if (ReferenceEquals(other, member)) return row;
            if (other.Team == member.Team) row++;
        }
        return member.Slot; // Not among them
    }

    /// <summary>
    /// Every check of a 0812 and the removal under one hold of the lock, so two leaders, an 080D or a launch at the same moment see the
    /// room before or after it.
    /// </summary>
    internal static RemoveOutcome Remove(GameSessionContext session, int roomId, int character, long now, out Room? room,
        out Member? removed, out Removal? way)
    {
        ArgumentNullException.ThrowIfNull(session);
        room = null;
        removed = null;
        way = null;
        if (session.CurrentSceneKey != ArenaProtocol.RoomSceneKey || session.PendingSceneKey != 0 ||
            !TryFind(session, out var own, out var leader)) return RemoveOutcome.NoRoom;
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (!own.MemberList.Contains(leader)) return RemoveOutcome.NoRoom;
            if (own.Id != roomId) return RemoveOutcome.OtherRoom;
            if (own.Phase == RoomPhase.Launched) return RemoveOutcome.Launched;
            if (RowOf(own.MemberList, leader) != 0 || leader.Phase != MemberPhase.Described) return RemoveOutcome.NotLeader;
            var target = own.MemberList.Find(item => item.PeerId == character);
            if (target is null || ReferenceEquals(target, leader) || target.Team != leader.Team || target.Phase != MemberPhase.Described)
                return RemoveOutcome.NoTarget;
            if (!own.World.TryGetScene(target.SourceScene, out var town)) return RemoveOutcome.NoTown;
            if (leader.RemovedAt is { } last && now - last < RoomCommands.RemovalMilliseconds) return RemoveOutcome.TooSoon;
            leader.RemovedAt = now;
            own.MemberList.Remove(target);
            if (own.Phase == RoomPhase.Countdown)
            {
                own.Phase = RoomPhase.Open;
                own.Generation = NextGeneration();
            }
            way = new Removal(target.Session, own, town, target.SourceSpawn);
            Removals.AddOrUpdate(target.Session, way);
            room = own;
            removed = target;
            return RemoveOutcome.Removed;
        }
    }

    /// <summary>The way back of a player who was removed, or false.</summary>
    internal static bool TryRemoval(GameSessionContext session, out Removal way) => Removals.TryGetValue(session, out way!);

    /// <summary>Drops the way back; the server does not use it afterwards.</summary>
    internal static void ForgetRemoval(GameSessionContext session)
    {
        if (!Removals.TryGetValue(session, out var way)) return;
        way.TryReturn();
        Removals.Remove(session);
    }
}
