using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The guild invitations waiting for an answer, in memory only: one out per connection and one in per connection.</summary>
internal static class GuildRegistry
{
    /// <summary>How often the deadlines are looked at while an invitation is open.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    /// <summary>One side of an invitation: its connection, its character, its body in the scene, its name and origin.</summary>
    internal sealed record Side(long Connection, int AccountId, int CharacterId, int Body, byte[] Name, ushort Origin)
    {
        public int Id => SocialId.Of(CharacterId);
    }

    internal sealed class Invite(Side inviter, Side target, int guildId, DateTimeOffset guildCreatedAt, string guildName, long deadlineAt)
    {
        public Side Inviter { get; } = inviter;
        public Side Target { get; } = target;
        public int GuildId { get; } = guildId;
        public DateTimeOffset GuildCreatedAt { get; } = guildCreatedAt;
        public string GuildName { get; } = guildName;
        public long DeadlineAt { get; } = deadlineAt;

        /// <summary>Whether its 7101 was queued; changed under the lock.</summary>
        public bool Offered { get; set; }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<long, Invite> ByInviter = [];
    private static readonly Dictionary<long, Invite> ByTarget = [];

    private static readonly HashSet<long> Answering = [];
    private static Timer? _timer;
    private static bool _ticking;

    /// <summary>The clock of the deadlines in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action? EnteredProbe { get; set; }

    internal static object Lock => Gate;

    /// <summary>Whether the connection has an invitation out.</summary>
    internal static bool IsInviting(long connection)
    {
        lock (Gate) return ByInviter.ContainsKey(connection);
    }

    /// <summary>
    /// Opens the invitation, or the client's code: the target is answering another (0xFFFF11B0) or inviting (0xFFFF11A9), the inviter's
    /// invitation is open (0xFFFF11B6).
    /// </summary>
    public static (int Code, Invite? Invite) TryOpen(Side inviter, Side target, int guildId, DateTimeOffset guildCreatedAt, string guildName)
    {
        ArgumentNullException.ThrowIfNull(inviter);
        ArgumentNullException.ThrowIfNull(target);
        var invite = new Invite(inviter, target, guildId, guildCreatedAt, guildName, Clock() + (long)GuildRules.InviteDeadline.TotalMilliseconds);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (ByTarget.ContainsKey(target.Connection))
                return (Guild.TargetReplying, null);
            if (ByInviter.ContainsKey(target.Connection))
                return (Guild.TargetInviting, null);
            if (ByInviter.ContainsKey(inviter.Connection) || Answering.Contains(inviter.Connection))
                return (Guild.OwnRequestOpen, null);
            ByInviter[inviter.Connection] = invite;
            ByTarget[target.Connection] = invite;
            if (!_ticking)
            {
                _ticking = true;
                (_timer ??= new Timer(static _ => Tock(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan)).Change(Tick, Tick);
            }
        }
        return (0, invite);
    }

    /// <summary>The inviter's 0A04 is on the wire: 7101 to the target while the invitation is open, else 710D to the inviter.</summary>
    public static void Offer(Invite invite)
    {
        ArgumentNullException.ThrowIfNull(invite);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!OpenLocked(invite))
            {
                Send(invite.Inviter, GuildWire.BuildInviteEnded());
                return;
            }
            invite.Offered = true;
            Send(invite.Target, GuildWire.BuildOffer(invite.Inviter.Id, invite.Inviter.Name, invite.Inviter.Origin, invite.GuildName));
        }
    }

    /// <summary>Whether an open invitation has this connection as its target.</summary>
    public static bool IsAsked(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByTarget.ContainsKey(connection);
        }
    }

    /// <summary>
    /// Takes the invitation of that character's id to this connection for its answer (0C11, 0C12); null when there is none.
    /// </summary>
    public static Invite? Take(long targetConnection, int inviterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByTarget.TryGetValue(targetConnection, out var invite) || invite.Inviter.Id != inviterId || !invite.Offered)
                return null;
            RemoveLocked(invite);
            Answering.Add(invite.Inviter.Connection);
            return invite;
        }
    }

    /// <summary>The frame of the answer ends the inviter's task: 7102 of its own invitation, 7103 or 710D.</summary>
    public static void Answered(Invite invite, byte[] toInviter)
    {
        ArgumentNullException.ThrowIfNull(invite);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            Answering.Remove(invite.Inviter.Connection);
            Send(invite.Inviter, toInviter);
        }
    }

    /// <summary>0C10: the inviter's invitation, if open, ends with 7104 to its target; the answer alone ends the inviter's task.</summary>
    public static Invite? Withdraw(long inviterConnection, int reason)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByInviter.TryGetValue(inviterConnection, out var invite) ? EndLocked(invite, reason, null) : null;
        }
    }

    /// <summary>The inviter may no longer invite (it left, or lost its rank): its invitation ends on both sides, 710D and 7104.</summary>
    public static Invite? EndOf(int inviterCharacter)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var invite = ByInviter.Values.FirstOrDefault(item => item.Inviter.CharacterId == inviterCharacter);
            return invite is null ? null : EndLocked(invite, Guild.Retracted, GuildWire.BuildInviteEnded());
        }
    }

    /// <summary>The guild ended: every invitation into it ends on both sides.</summary>
    public static int EndGuild(int guildId) => EndAll(invite => invite.GuildId == guildId);

    /// <summary>A block was made between two characters: the invitations between them end on both sides.</summary>
    public static int EndBetween(int characterA, int characterB) => EndAll(invite =>
        invite.Inviter.CharacterId == characterA && invite.Target.CharacterId == characterB ||
        invite.Inviter.CharacterId == characterB && invite.Target.CharacterId == characterA);

    private static int EndAll(Func<Invite, bool> which)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var ending = ByInviter.Values.Where(which).ToArray();
            foreach (var invite in ending)
                EndLocked(invite, Guild.Retracted, GuildWire.BuildInviteEnded());
            return ending.Length;
        }
    }

    /// <summary>
    /// The connection ended: its invitation out ends with 7104 [id][0xFFFF11AA] to the target, its invitation in with 710D to the inviter.
    /// </summary>
    public static int Closed(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            var ended = 0;
            Answering.Remove(connection);
            if (ByInviter.TryGetValue(connection, out var asked))
            {
                EndLocked(asked, Guild.ConnectionLost, null);
                ended++;
            }
            if (ByTarget.TryGetValue(connection, out var invite))
            {
                RemoveLocked(invite);
                if (invite.Offered)
                    Send(invite.Inviter, GuildWire.BuildInviteEnded());
                ended++;
            }
            return ended;
        }
    }

    /// <summary>
    /// The invitations past their deadline end: 7104 [id][1] to the target; to the inviter 7103 of the body it invited while both stand in
    /// one scene, else 710D.
    /// </summary>
    public static int Sweep()
    {
        var now = Clock();
        Invite[] due;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            due = [.. ByInviter.Values.Where(invite => invite.DeadlineAt <= now)];
        }
        var ended = 0;
        foreach (var invite in due)
        {
            var frame = Closing(invite);
            lock (Gate)
            {
                EnteredProbe?.Invoke();
                if (!OpenLocked(invite))
                    continue;
                EndLocked(invite, Guild.Retracted, frame);
                ended++;
            }
        }
        lock (Gate)
        {
            if (ByInviter.Count == 0 && _ticking)
            {
                _ticking = false;
                _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }
        return ended;
    }

    /// <summary>The frame that ends the inviter's task without a new member: 7103 while its body is there to be named, else 710D.</summary>
    public static byte[] Closing(Invite invite)
    {
        ArgumentNullException.ThrowIfNull(invite);
        return ScenePresence.InOneScene(invite.Inviter.Connection, invite.Target.Connection)
            ? GuildWire.BuildDeclined(invite.Target.Body)
            : GuildWire.BuildInviteEnded();
    }

    /// <summary>7102 to the other members, one frame each.</summary>
    public static int TellJoined(IReadOnlyList<long> connections, byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(connections);
        var told = 0;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            foreach (var connection in connections)
                if (!ByInviter.ContainsKey(connection) && !Answering.Contains(connection) && PartyDelivery.Enqueue(connection, packet))
                    told++;
        }
        return told;
    }

    private static bool OpenLocked(Invite invite) =>
        ByInviter.TryGetValue(invite.Inviter.Connection, out var open) && ReferenceEquals(open, invite);

    private static Invite EndLocked(Invite invite, int reason, byte[]? toInviter)
    {
        RemoveLocked(invite);
        if (!invite.Offered)
            return invite;
        Send(invite.Target, GuildWire.BuildWithdrawn(invite.Inviter.Id, reason));
        if (toInviter is not null)
            Send(invite.Inviter, toInviter);
        return invite;
    }

    private static void RemoveLocked(Invite invite)
    {
        if (ByInviter.TryGetValue(invite.Inviter.Connection, out var asked) && ReferenceEquals(asked, invite))
            ByInviter.Remove(invite.Inviter.Connection);
        if (ByTarget.TryGetValue(invite.Target.Connection, out var targeted) && ReferenceEquals(targeted, invite))
            ByTarget.Remove(invite.Target.Connection);
    }

    private static void Send(Side side, byte[] packet) => PartyDelivery.Enqueue(side.Connection, packet);

    private static void Tock()
    {
        try
        {
            Guild.Expired(Sweep());
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"guild: the deadlines failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>Hook: forgets every invitation.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            ByInviter.Clear();
            ByTarget.Clear();
            Answering.Clear();
        }
    }
}
