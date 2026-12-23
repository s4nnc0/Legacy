using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The parties and the invitations waiting for an answer, in memory only (a restart forgets them).</summary>
internal static partial class PartyRegistry
{
    /// <summary>How long an invitation waits for the target's answer.</summary>
    public static readonly TimeSpan InviteDeadline = TimeSpan.FromSeconds(60);

    /// <summary>How long a member whose connection ended keeps its place (6B0A at the end, 6B06 after it).</summary>
    public static readonly TimeSpan LinkGrace = TimeSpan.FromMinutes(5);

    /// <summary>How often the deadlines are looked at.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    /// <summary>One side of an invitation.</summary>
    internal sealed record Side(long Connection, int AccountId, int CharacterId, int Body, byte[] Name, ushort Origin, byte Camp)
    {
        /// <summary>The inviter's Invite Message for its 6B01; empty without one.</summary>
        public byte[] Message { get; init; } = [];
    }

    internal sealed record Invite(Side Inviter, Side Target, long DeadlineAt);

    /// <summary>
    /// What 0602 did: the client's code (0 joined), and for a member who joined the others and the leader's index for its 6B03.
    /// </summary>
    internal sealed record Joining(int Code, IReadOnlyList<PartyWire.Entry> Others, int LeaderIndex, Invite? Invite);

    /// <summary>What one sweep of the deadlines did.</summary>
    internal readonly record struct Swept(int Invites, int Members);

    private sealed class Member(int characterId, byte[] name, ushort origin, long connection)
    {
        public int CharacterId { get; } = characterId;
        public byte[] Name { get; } = name;
        public ushort Origin { get; } = origin;
        public long Connection { get; set; } = connection;
        public long LostAt { get; set; }
        public bool InBattle { get; set; }
        public int Id => SocialId.Of(CharacterId);
        public PartyWire.Entry Entry => new(Id, Name, Origin, Connection != 0);
    }

    private sealed class Group
    {
        public readonly List<Member> Members = new(PartyWire.Capacity);
        public Member Leader = null!;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, (Group Group, Member Member)> ByCharacter = [];
    private static readonly Dictionary<long, Invite> ByInviter = [];
    private static readonly Dictionary<long, Invite> ByTarget = [];
    private static readonly HashSet<Member> Lost = [];
    private static Timer? _timer;

    /// <summary>The clock of the deadlines in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action? EnteredProbe { get; set; }

    internal static object Lock => Gate;

    /// <summary>Opens the invitation unless a refusal holds, in the order of the client's codes.</summary>
    public static int TryInvite(Side inviter, Side target)
    {
        ArgumentNullException.ThrowIfNull(inviter);
        ArgumentNullException.ThrowIfNull(target);
        var invite = new Invite(inviter, target, Clock() + (long)InviteDeadline.TotalMilliseconds);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var party = ByCharacter.TryGetValue(inviter.CharacterId, out var found) ? found.Group : null;
            if (party is not null && party.Leader.CharacterId != inviter.CharacterId)
                return Party.NotLeader;
            if ((party?.Members.Count ?? 1) + (ByInviter.ContainsKey(inviter.Connection) ? 1 : 0) >= PartyWire.Capacity)
                return Party.Full;
            if (ByCharacter.ContainsKey(target.CharacterId))
                return Party.InParty;
            if (ByTarget.ContainsKey(target.Connection))
                return Party.TargetReplying;
            if (ByInviter.ContainsKey(target.Connection))
                return Party.TargetInviting;
            if (ByInviter.ContainsKey(inviter.Connection))
                return Party.OwnRequestOpen;
            if (Party.RefusesOtherCamp && inviter.Camp != 0 && target.Camp != 0 && inviter.Camp != target.Camp)
                return Party.OtherCamp;
            ByInviter[inviter.Connection] = invite;
            ByTarget[target.Connection] = invite;
            Send(target.Connection, PartyWire.BuildOffer(inviter.Body, inviter.Name, inviter.Origin, inviter.Message));
        }
        StartTimer();
        return 0;
    }

    /// <summary>
    /// 0602 Yes from the target of the invitation of the body <paramref name="inviterBody"/>: 0xFFFF11AB when there is none.
    /// </summary>
    public static Joining Accept(long targetConnection, int inviterBody)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByTarget.TryGetValue(targetConnection, out var invite) || invite.Inviter.Body != inviterBody)
                return new Joining(Party.CannotRespond, [], 0, null);
            RemoveLocked(invite);
            var inviter = invite.Inviter;
            var target = invite.Target;
            var party = ByCharacter.TryGetValue(inviter.CharacterId, out var found) ? found.Group : null;
            var code = party is not null && party.Members.Count >= PartyWire.Capacity ? Party.Full
                : ByCharacter.ContainsKey(target.CharacterId) ? Party.InParty
                : party is not null && party.Leader.CharacterId != inviter.CharacterId ? Party.CannotRespond
                : 0;
            if (code != 0)
            {
                Send(inviter.Connection, PartyWire.BuildDeclined(target.Body));
                return new Joining(code, [], 0, invite);
            }
            // The member who joins can no longer invite: its own invitation out ends on both sides.
            CancelOutgoingLocked(targetConnection, Party.Retracted);
            if (party is null)
            {
                party = new Group();
                var leader = new Member(inviter.CharacterId, inviter.Name, inviter.Origin, inviter.Connection);
                party.Members.Add(leader);
                party.Leader = leader;
                ByCharacter[leader.CharacterId] = (party, leader);
            }
            var joined = new Member(target.CharacterId, target.Name, target.Origin, targetConnection);
            var entry = joined.Entry;
            foreach (var member in party.Members)
                Send(member.Connection, PartyWire.BuildJoined(entry), entry);
            var others = party.Members.Select(member => member.Entry).ToArray();
            var leaderIndex = party.Members.IndexOf(party.Leader);
            party.Members.Add(joined);
            ByCharacter[joined.CharacterId] = (party, joined);
            return new Joining(0, others, leaderIndex, invite);
        }
    }

    /// <summary>0603 No: the invitation of that body ends and its inviter gets 6B04; null when there was none.</summary>
    public static Invite? Decline(long targetConnection, int inviterBody)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByTarget.TryGetValue(targetConnection, out var invite) || invite.Inviter.Body != inviterBody)
                return null;
            RemoveLocked(invite);
            Send(invite.Inviter.Connection, PartyWire.BuildDeclined(invite.Target.Body));
            return invite;
        }
    }

    /// <summary>
    /// 0604: the invitation to that body ends and its target gets 6B05 with <paramref name="reason"/>; null when there was none.
    /// </summary>
    public static Invite? Retract(long inviterConnection, int targetBody, int reason)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByInviter.TryGetValue(inviterConnection, out var invite) || invite.Target.Body != targetBody)
                return null;
            RemoveLocked(invite);
            Send(invite.Target.Connection, PartyWire.BuildWithdrawn(invite.Inviter.Body, reason));
            return invite;
        }
    }

    /// <summary>0605 from the leader: the member of <paramref name="id"/> leaves on 6B07 (0x100 to itself).</summary>
    public static int Expel(int characterId, int id) => Command(characterId, id, leaderOnly: true, (party, self, member) =>
    {
        RemoveMemberLocked(party, member!, PartyWire.Expelled);
        return 0;
    });

    /// <summary>0607 from the leader: the member of <paramref name="id"/> leads; 6B08 to the others, 0x100 to the new leader.</summary>
    public static int Delegate(int characterId, int id) => Command(characterId, id, leaderOnly: true, (party, self, member) =>
    {
        CancelOutgoingLocked(self.Connection, Party.Retracted);
        var leader = member!;
        party.Leader = leader;
        foreach (var other in party.Members)
            Send(other.Connection, PartyWire.BuildMember(PartyWire.Leader, other == leader ? PartyWire.Self : leader.Id));
        return 0;
    });

    /// <summary>0606: the member leaves on 6B06 (0x100 to itself); a leader's place goes to the first member left.</summary>
    public static int Leave(int characterId) => Command(characterId, null, leaderOnly: false, (party, self, _) =>
    {
        if (party.Leader == self)
            CancelOutgoingLocked(self.Connection, Party.Retracted);
        RemoveMemberLocked(party, self, PartyWire.Left);
        return 0;
    });

    /// <summary>0608 from the leader: the party ends on 6B09 with the leader's id (0x100 to the leader).</summary>
    public static int Disband(int characterId) => Command(characterId, null, leaderOnly: true, (party, self, _) =>
    {
        CancelOutgoingLocked(self.Connection, Party.Retracted);
        foreach (var member in party.Members)
        {
            Send(member.Connection, PartyWire.BuildMember(PartyWire.Disbanded, member == self ? PartyWire.Self : self.Id));
            ByCharacter.Remove(member.CharacterId);
            Lost.Remove(member);
        }
        party.Members.Clear();
        return 0;
    });

    /// <summary>
    /// The checks the membership commands share: no party 0xFFFF10EC, not the leader 0xFFFF10EF, an id below the social ids 0xFFFF10EC, the
    /// own id or an id that is no member 0xFFFF11B3.
    /// </summary>
    private static int Command(int characterId, int? id, bool leaderOnly, Func<Group, Member, Member?, int> act)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByCharacter.TryGetValue(characterId, out var own))
                return Party.NoMembers;
            if (leaderOnly && own.Group.Leader != own.Member)
                return Party.NotLeader;
            Member? member = null;
            if (id is { } named)
            {
                if (!SocialId.TryCharacter(named, out var other))
                    return Party.NoMembers;
                member = own.Group.Members.FirstOrDefault(item => item.CharacterId == other);
                if (member is null || member == own.Member)
                    return Party.NotWithThat;
            }
            return act(own.Group, own.Member, member);
        }
    }

    public static (int Invites, bool Lost) Closed(long connection, int characterId)
    {
        int invites;
        var lost = false;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            invites = CancelOutgoingLocked(connection, Party.ConnectionLost) ? 1 : 0;
            if (ByTarget.TryGetValue(connection, out var invite))
            {
                RemoveLocked(invite);
                Send(invite.Inviter.Connection, PartyWire.BuildDeclined(invite.Target.Body));
                invites++;
            }
            if (characterId > 0 && ByCharacter.TryGetValue(characterId, out var own) && own.Member.Connection == connection && connection != 0)
            {
                own.Member.Connection = 0;
                own.Member.LostAt = Clock();
                Lost.Add(own.Member);
                foreach (var member in own.Group.Members)
                    if (member != own.Member)
                        Send(member.Connection, PartyWire.BuildMember(PartyWire.LinkLost, own.Member.Id));
                lost = true;
            }
        }
        if (lost)
            StartTimer();
        return (invites, lost);
    }

    /// <summary>
    /// The invitations between the two characters, in either direction, end on both sides: 6B05 [id][1] to the target and 6B04 to the
    /// inviter.
    /// </summary>
    public static int CancelInvitesBetween(int characterA, int characterB)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var between = ByInviter.Values.Where(invite =>
                (invite.Inviter.CharacterId == characterA && invite.Target.CharacterId == characterB) ||
                (invite.Inviter.CharacterId == characterB && invite.Target.CharacterId == characterA)).ToArray();
            foreach (var invite in between)
            {
                RemoveLocked(invite);
                Send(invite.Target.Connection, PartyWire.BuildWithdrawn(invite.Inviter.Body, Party.Retracted));
                Send(invite.Inviter.Connection, PartyWire.BuildDeclined(invite.Target.Body));
            }
            return between.Length;
        }
    }

    /// <summary>
    /// The invitations past their deadline end (6B04 to the inviter, 6B05 [id][1] to the target) and the members whose link is lost past
    /// <see cref="LinkGrace"/> leave (6B06 to the others).
    /// </summary>
    public static Swept Sweep()
    {
        var now = Clock();
        var invites = 0;
        var members = 0;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            List<Invite>? expired = null;
            foreach (var invite in ByInviter.Values)
                if (invite.DeadlineAt <= now)
                    (expired ??= []).Add(invite);
            if (expired is not null)
                foreach (var invite in expired)
                {
                    RemoveLocked(invite);
                    Send(invite.Inviter.Connection, PartyWire.BuildDeclined(invite.Target.Body));
                    Send(invite.Target.Connection, PartyWire.BuildWithdrawn(invite.Inviter.Body, Party.Retracted));
                    invites++;
                }
            List<Member>? gone = null;
            foreach (var member in Lost)
                if (now - member.LostAt >= GraceOf(member))
                    (gone ??= []).Add(member);
            if (gone is not null)
                foreach (var member in gone)
                {
                    Lost.Remove(member);
                    if (ByCharacter.TryGetValue(member.CharacterId, out var own) && own.Member == member)
                    {
                        RemoveMemberLocked(own.Group, member, PartyWire.Left);
                        members++;
                    }
                }
        }
        return new Swept(invites, members);
    }

    /// <summary>What a connection's client should hold of its party, from the registry now.</summary>
    public static (PartyWire.Entry[] Others, int LeaderId)? ViewOf(long connection, int characterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ViewLocked(connection, characterId);
        }
    }

    private static (PartyWire.Entry[] Others, int LeaderId)? ViewLocked(long connection, int characterId)
    {
        if (connection == 0 || !ByCharacter.TryGetValue(characterId, out var own) || own.Member.Connection != connection)
            return null;
        var others = own.Group.Members.Where(member => member != own.Member).Select(member => member.Entry).ToArray();
        return (others, own.Group.Leader == own.Member ? PartyWire.Self : own.Group.Leader.Id);
    }

    public static int Repair(long connection, int characterId, PartyMirror client)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var view = ViewLocked(connection, characterId);
            var copy = client.Copy();
            var frames = 0;
            var wanted = view?.Others ?? [];
            foreach (var id in copy.Others.ToArray())
                if (!wanted.Any(entry => entry.Id == id))
                {
                    var packet = PartyWire.BuildMember(PartyWire.Left, id);
                    copy.Apply(packet);
                    PartyDelivery.Enqueue(connection, packet);
                    frames++;
                }
            foreach (var entry in wanted)
                if (!copy.Holds(entry.Id) && copy.Others.Count < PartyWire.Capacity - 1)
                {
                    var packet = PartyWire.BuildJoined(entry);
                    copy.Apply(packet);
                    PartyDelivery.Enqueue(connection, packet, entry);
                    frames++;
                }
            if (view is { } party && copy.LeaderId != party.LeaderId)
            {
                PartyDelivery.Enqueue(connection, PartyWire.BuildMember(PartyWire.Leader, party.LeaderId));
                frames++;
            }
            return frames;
        }
    }

    /// <summary>The listeners of a party line (<see cref="PartyChat"/>) of the character on this connection.</summary>
    public static (int CharacterId, long Connection)[]? LinkedOthers(long connection, int characterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (connection == 0 || !ByCharacter.TryGetValue(characterId, out var own) || own.Member.Connection != connection)
                return null;
            return [.. own.Group.Members.Where(member => member != own.Member && member.Connection != 0)
                .Select(member => (member.CharacterId, member.Connection))];
        }
    }

    /// <summary>The characters in a party.</summary>
    internal static int Members
    {
        get
        {
            lock (Gate) return ByCharacter.Count;
        }
    }

    private static void RemoveMemberLocked(Group party, Member member, ushort opcode)
    {
        party.Members.Remove(member);
        ByCharacter.Remove(member.CharacterId);
        Lost.Remove(member);
        if (party.Leader == member && party.Members.Count > 0)
            party.Leader = party.Members[0];
        foreach (var other in party.Members)
            Send(other.Connection, PartyWire.BuildMember(opcode, member.Id));
        Send(member.Connection, PartyWire.BuildMember(opcode, PartyWire.Self));
        if (party.Members.Count != 1)
            return;
        // A party of one ends without a frame: the last member's client holds only itself after the removal.
        var last = party.Members[0];
        ByCharacter.Remove(last.CharacterId);
        Lost.Remove(last);
        party.Members.Clear();
    }

    /// <summary>
    /// The invitation out of <paramref name="connection"/>, if open, ends: 6B05 [id][reason] to its target, and 6B04 to the inviter unless
    /// the reason is its lost connection.
    /// </summary>
    private static bool CancelOutgoingLocked(long connection, int reason)
    {
        if (connection == 0 || !ByInviter.TryGetValue(connection, out var invite))
            return false;
        RemoveLocked(invite);
        Send(invite.Target.Connection, PartyWire.BuildWithdrawn(invite.Inviter.Body, reason));
        if (reason != Party.ConnectionLost)
            Send(invite.Inviter.Connection, PartyWire.BuildDeclined(invite.Target.Body));
        return true;
    }

    private static void RemoveLocked(Invite invite)
    {
        if (ByInviter.TryGetValue(invite.Inviter.Connection, out var asked) && ReferenceEquals(asked, invite))
            ByInviter.Remove(invite.Inviter.Connection);
        if (ByTarget.TryGetValue(invite.Target.Connection, out var targeted) && ReferenceEquals(targeted, invite))
            ByTarget.Remove(invite.Target.Connection);
    }

    /// <summary>A frame to one connection's FIFO (a leaf lock; nothing when the member has no connection).</summary>
    private static void Send(long connection, byte[] packet, PartyWire.Entry? entry = null)
    {
        if (connection != 0)
            PartyDelivery.Enqueue(connection, packet, entry);
    }

    /// <summary>The one timer of the registry, made at the first invitation or lost link.</summary>
    private static void StartTimer()
    {
        if (Volatile.Read(ref _timer) is not null)
            return;
        var timer = new Timer(static _ => Tock(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (Interlocked.CompareExchange(ref _timer, timer, null) is not null)
        {
            timer.Dispose();
            return;
        }
        timer.Change(Tick, Tick);
    }

    private static void Tock()
    {
        try
        {
            Party.Expired(Sweep());
            PartyDelivery.Check();
            SocialPresence.DropStaleMarks(Clock());
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"party: the deadlines failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>Hook: forgets every party and invitation.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            ByCharacter.Clear();
            ByInviter.Clear();
            ByTarget.Clear();
            Lost.Clear();
        }
    }
}
