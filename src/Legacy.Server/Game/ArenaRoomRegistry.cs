using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Arena rooms shared by every Game connection: two teams of four places.</summary>
public static partial class ArenaRoomRegistry
{
    public enum RoomPhase { Open, Countdown, Launched }

    public enum MemberPhase { Created, Joined, Described }

    public sealed partial class Member
    {
        internal Member(GameSessionContext session, int team, int slot, int sourceScene, SceneSpawn sourceSpawn)
        {
            Session = session;
            ConnectionId = session.ConnectionId;
            Account = session.AccountId;
            Character = session.CharacterId;
            Team = team;
            Slot = slot;
            SourceScene = sourceScene;
            SourceSpawn = sourceSpawn;
        }

        public GameSessionContext Session { get; }
        public long ConnectionId { get; }
        public int Account { get; }
        public int Character { get; }
        public int Team { get; }
        public int Slot { get; }
        public int SourceScene { get; }
        public SceneSpawn SourceSpawn { get; }
        public MemberPhase Phase { get; internal set; }
        public bool Ready { get; internal set; }

        /// <summary>The row id other players see.</summary>
        public int PeerId => 0x200 + Team * ArenaWireCodec.TeamCapacity + Slot;
    }

    public sealed class Room
    {
        internal Room(int id, WorldSnapshot world, byte[] configuration, ArenaWireCodec.CreateSettings settings)
        {
            Id = id;
            World = world;
            Configuration = configuration;
            Settings = settings;
        }

        public int Id { get; }
        public WorldSnapshot World { get; }
        public byte[] Configuration { get; }
        public ArenaWireCodec.CreateSettings Settings { get; }

        /// <summary>The room's mode (configuration wire 6): 0x10 Arena, 1 Melee, 0 Mock Battle.</summary>
        public byte Mode => Configuration[6];

        /// <summary>The room's map.</summary>
        public byte Map => Configuration[56];

        /// <summary>The Forces of team 0 and team 1.</summary>
        public byte OwnForce => Configuration[7];
        public byte EnemyForce => Configuration[8];

        /// <summary>The battlefield row the room was created from.</summary>
        public byte Battlefield => Configuration[62];

        public RoomPhase Phase { get; internal set; }
        public long Generation { get; internal set; }
        internal long PreparationDeadline;
        internal bool ForcedPreparationStart;
        internal List<Member> MemberList { get; } = [];

        public IReadOnlyList<Member> Members() => ArenaRoomRegistry.Members(this);
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, Room> Rooms = [];
    private static int _nextRoomId = 0x00A00000;
    private static long _nextGeneration;

    /// <summary>Hook: a connection that is no longer attached leaves its room before launch.</summary>
    public static Func<long, bool> IsConnected { get; set; } = ScenePresence.IsAttached;

    public static Room Create(GameSessionContext session, WorldSnapshot world, byte[] configuration,
        ArenaWireCodec.CreateSettings settings, int sourceScene, SceneSpawn sourceSpawn)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(configuration);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            RemoveLocked(session.ConnectionId, session.CharacterId);
            var room = new Room(Interlocked.Increment(ref _nextRoomId), world, configuration, settings);
            room.MemberList.Add(new Member(session, 0, 0, sourceScene, sourceSpawn) { Phase = MemberPhase.Created });
            Rooms.Add(room.Id, room);
            IndexLocked(session.ConnectionId, room);
            return room;
        }
    }

    /// <summary>0805: the creator confirms its own room; anyone else takes a free place.</summary>
    public static bool TryJoin(GameSessionContext session, int roomId, int sourceScene, SceneSpawn sourceSpawn,
        out Room room, out Member member, out string refusal) =>
        TryJoin(session, roomId, sourceScene, sourceSpawn, null, out room, out member, out refusal);

    /// <summary>0805 with a required team: a Melee player joins the team of its own Force.</summary>
    public static bool TryJoin(GameSessionContext session, int roomId, int sourceScene, SceneSpawn sourceSpawn, int? requiredTeam,
        out Room room, out Member member, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(session);
        member = null!;
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            PruneLocked();
            if (!Rooms.TryGetValue(roomId, out room!))
            {
                refusal = "no such room";
                return false;
            }
            var own = room.MemberList.FirstOrDefault(candidate => candidate.ConnectionId == session.ConnectionId);
            if (own is not null)
            {
                if (own.Phase != MemberPhase.Created || own.Character != session.CharacterId)
                {
                    refusal = $"already in the room ({own.Phase})";
                    return false;
                }
                own.Phase = MemberPhase.Joined;
                member = own;
                refusal = "";
                return true;
            }
            if (room.Phase != RoomPhase.Open)
            {
                refusal = $"room is {room.Phase}";
                return false;
            }
            var counts = new int[ArenaWireCodec.TeamCount];
            foreach (var candidate in room.MemberList) counts[candidate.Team]++;
            var team = requiredTeam ?? (counts[1] <= counts[0] ? 1 : 0);
            if (counts[team] >= ArenaWireCodec.TeamCapacity)
            {
                refusal = "room is full";
                return false;
            }
            var members = room.MemberList;
            var slot = Enumerable.Range(0, ArenaWireCodec.TeamCapacity)
                .First(index => members.All(candidate => candidate.Team != team || candidate.Slot != index));
            RemoveLocked(session.ConnectionId, session.CharacterId);
            member = new Member(session, team, slot, sourceScene, sourceSpawn) { Phase = MemberPhase.Joined };
            room.MemberList.Add(member);
            IndexLocked(session.ConnectionId, room);
            refusal = "";
            return true;
        }
    }

    public static bool TryFind(GameSessionContext session, out Room room, out Member member)
    {
        ArgumentNullException.ThrowIfNull(session);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (FindIndexedLocked(session, out room, out member) is { } indexed)
                return indexed;
            foreach (var candidate in Rooms.Values)
            {
                var found = candidate.MemberList.FirstOrDefault(item => item.ConnectionId == session.ConnectionId);
                if (found is not null && found.Account == session.AccountId && found.Character == session.CharacterId)
                {
                    room = candidate;
                    member = found;
                    return true;
                }
            }
        }
        room = null!;
        member = null!;
        return false;
    }

    public static bool TryGet(int roomId, out Room room)
    {
        var pruned = PruneFirst();
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            return Rooms.TryGetValue(roomId, out room!);
        }
    }

    public static void SetPhase(Member member, MemberPhase phase)
    {
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms)) member.Phase = phase;
    }

    public static void SetReady(Member member, bool ready, Room? room = null)
    {
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (room is { Phase: RoomPhase.Countdown, ForcedPreparationStart: true }) return;
            member.Ready = ready;
        }
    }

    /// <summary>The members of a room at this moment.</summary>
    public static IReadOnlyList<Member> Members(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms)) return room.MemberList.ToArray();
    }

    /// <summary>Ids of the rooms still open for joining, oldest first (at most 160, the client's cache).</summary>
    public static IReadOnlyList<int> OpenRoomIds() => OpenRoomIds((byte?)null);

    /// <summary>The open rooms of one room mode (a kind never lists another kind's rooms).</summary>
    public static IReadOnlyList<int> OpenRoomIds(byte? mode) => OpenRoomIds(room => mode is null || room.Mode == mode);

    /// <summary>The open rooms a viewer may see (a kind, a battlefield, a faction).</summary>
    public static IReadOnlyList<int> OpenRoomIds(Func<Room, bool> visible)
    {
        ArgumentNullException.ThrowIfNull(visible);
        var pruned = PruneFirst();
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            return Rooms.Values.Where(room => room.Phase == RoomPhase.Open && visible(room))
                .Select(room => room.Id).Order().Take(ArenaWireCodec.MaximumCachedRoomIds).ToArray();
        }
    }

    /// <summary>The rooms a viewer may see in every phase, oldest first (Quick Melee counts battles and recruiting rooms).</summary>
    public static IReadOnlyList<Room> Snapshot(Func<Room, bool> visible)
    {
        ArgumentNullException.ThrowIfNull(visible);
        var pruned = PruneFirst();
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            return Rooms.Values.Where(visible).OrderBy(room => room.Id).ToArray();
        }
    }

    public static (int Rooms, int Players) Counts() => Counts((byte?)null);

    /// <summary>The rooms of these ids and their players.</summary>
    public static (ushort Rooms, ushort Players) Members(IReadOnlyList<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            var rooms = ids.Select(id => Rooms.TryGetValue(id, out var room) ? room : null).Where(room => room is not null).ToArray();
            return ((ushort)Math.Min(rooms.Length, ushort.MaxValue), (ushort)Math.Min(rooms.Sum(room => room!.MemberList.Count), ushort.MaxValue));
        }
    }

    public static (int Rooms, int Players) Counts(byte? mode)
    {
        var pruned = PruneFirst();
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (!pruned) PruneLocked();
            var rooms = Rooms.Values.Where(room => mode is null || room.Mode == mode).ToArray();
            return (rooms.Length, rooms.Sum(room => room.MemberList.Count));
        }
    }

    /// <summary>The descriptor rows a recipient sees: its own row with 0x100, every other with its peer id.</summary>
    public static IReadOnlyList<ArenaWireCodec.RoomPlayer> Project(Room room, long recipientConnection,
        Func<Member, Domain.Character?> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var players = new List<ArenaWireCodec.RoomPlayer>();
        var members = Members(room);
        foreach (var member in members)
        {
            if (characters(member) is not { } character) continue;
            players.Add(new ArenaWireCodec.RoomPlayer(member.Team, RowOf(members, member), character, member.Ready,
                member.ConnectionId == recipientConnection, member.PeerId) { Pick = member.Pick });
        }
        return players;
    }

    /// <summary>Removes the connection from its room before launch; an emptied room is closed.</summary>
    public static bool Leave(GameSessionContext session, out Room? room)
    {
        ArgumentNullException.ThrowIfNull(session);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            room = Rooms.Values.FirstOrDefault(candidate =>
                candidate.MemberList.Any(item => item.ConnectionId == session.ConnectionId));
            if (room is null) return false;
            room.MemberList.RemoveAll(item => item.ConnectionId == session.ConnectionId);
            if (room.Phase == RoomPhase.Countdown)
            {
                room.Phase = RoomPhase.Open;
                room.Generation = NextGeneration();
            }
            if (room.MemberList.Count == 0) Rooms.Remove(room.Id);
            return true;
        }
    }

    public static long NextGeneration() => Interlocked.Increment(ref _nextGeneration);

    /// <summary>The launch barrier: at least one player in each team, every player described (in the room scene) and ready.</summary>
    public static bool TryBeginCountdown(Room room, out long generation)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            generation = 0;
            PruneLocked();
            var members = room.MemberList;
            var expired = PreparationExpired(room);
            if (expired)
            {
                if (room.Phase != RoomPhase.Open || !Rooms.ContainsKey(room.Id) || members.Count == 0 ||
                    (!AnyTeamRule && (!members.Any(item => item.Team == 0) || !members.Any(item => item.Team == 1))) ||
                    members.Any(item => item.Phase != MemberPhase.Described))
                    return false;
            }
            else
            {
                if (AnyTeamRule) { if (!AnyTeamMayStart(room, members)) return false; } else
                if (room.Phase != RoomPhase.Open || !Rooms.ContainsKey(room.Id) ||
                    !members.Any(item => item.Team == 0) || !members.Any(item => item.Team == 1) ||
                    members.Any(item => !item.Ready || item.Phase != MemberPhase.Described))
                    return false;
            }
            // At expiry the server readies every described seat.
            room.ForcedPreparationStart = expired;
            if (expired)
                foreach (var member in members) member.Ready = true;
            room.Phase = RoomPhase.Countdown;
            room.Generation = generation = NextGeneration();
            return true;
        }
    }

    public static bool CancelCountdown(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (room.Phase != RoomPhase.Countdown || room.ForcedPreparationStart) return false;
            room.Phase = RoomPhase.Open;
            room.Generation = NextGeneration();
            return true;
        }
    }

    /// <summary>The countdown of this generation ended with the same players still ready: the room is launched.</summary>
    public static bool TryLaunch(Room room, long generation, out IReadOnlyList<Member> members)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            members = [];
            PruneLocked();
            if (room.Phase != RoomPhase.Countdown || room.Generation != generation || !Rooms.ContainsKey(room.Id) ||
                room.MemberList.Any(item => item.Phase != MemberPhase.Described || (!room.ForcedPreparationStart && !item.Ready)))
                return false;
            room.Phase = RoomPhase.Launched;
            members = room.MemberList.ToArray();
            return true;
        }
    }

    /// <summary>A launched room leaves the registry once its battle has its players.</summary>
    public static void Close(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
            if (Rooms.TryGetValue(room.Id, out var current) && ReferenceEquals(current, room))
                Rooms.Remove(room.Id);
    }

    /// <summary>A failed launch returns the room to waiting, every player not ready.</summary>
    public static void Reopen(Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (room.Phase != RoomPhase.Launched) return;
            room.Phase = RoomPhase.Open;
            room.Generation = NextGeneration();
            room.ForcedPreparationStart = false;
            ResetPreparationDeadline(room);
            foreach (var member in room.MemberList) member.Ready = false;
        }
    }

    /// <summary>Hook: forgets every room.</summary>
    public static void Reset()
    {
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            Rooms.Clear();
            _nextRoomId = 0x00A00000;
            MemberRooms.Clear();
            Departed.Clear();
        }
    }

    /// <summary>The connection or character leaves every room that has not launched (it is going into another one).</summary>
    private static void RemoveLocked(long connectionId, int character)
    {
        foreach (var room in Rooms.Values.ToArray())
        {
            if (room.Phase == RoomPhase.Launched) continue;
            DropLocked(room, item => item.ConnectionId == connectionId || item.Character == character, resetCountdown: false);
        }
    }

    /// <summary>Members whose Game connection closed leave their room; a counting-down room waits again.</summary>
    private static void PruneLocked()
    {
        foreach (var room in Rooms.Values.ToArray())
        {
            if (room.Phase == RoomPhase.Launched) continue;
            DropLocked(room, item => !Connected(item.ConnectionId), resetCountdown: true);
        }
    }

    private static bool Connected(long connectionId)
    {
        if (LockProbe.SceneGate is not { } sceneGate)
            return IsConnected(connectionId);
        using (LockProbe.Hold(sceneGate, LockProbe.Site.RoomScene))
            return IsConnected(connectionId);
    }
}
