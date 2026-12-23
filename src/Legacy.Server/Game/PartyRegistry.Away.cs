namespace Legacy.Server.Game;

/// <summary>
/// A member away from the town: its Game connection ended for a battle or while another connection of its character lives.
/// </summary>
internal static partial class PartyRegistry
{
    /// <summary>How long a member away in a battle keeps its place (6B06 to the others after it).</summary>
    public static readonly TimeSpan BattleGrace = TimeSpan.FromMinutes(30);

    /// <summary>
    /// What <see cref="Bind"/> found: the party block of the connection's room state (null: solo) and how many 6B0B it queued.
    /// </summary>
    internal sealed record Binding(PartyRoster.Block? Block, int Back);

    public static (int Invites, bool Away) Away(long connection, int characterId, bool battle)
    {
        int invites;
        var away = false;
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
            if (characterId > 0 && connection != 0 && ByCharacter.TryGetValue(characterId, out var own) && own.Member.Connection == connection)
            {
                own.Member.Connection = 0;
                own.Member.LostAt = Clock();
                own.Member.InBattle = battle;
                Lost.Add(own.Member);
                away = true;
            }
        }
        if (away)
            StartTimer();
        return (invites, away);
    }

    /// <summary>The room state 03:01 of <paramref name="connection"/> is built (under its send gate).</summary>
    public static Binding Bind(long connection, int characterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (connection == 0 || characterId <= 0 || !ByCharacter.TryGetValue(characterId, out var own))
                return new Binding(null, 0);
            var back = 0;
            var member = own.Member;
            if (member.Connection != connection)
            {
                var had = member.Connection;
                member.Connection = connection;
                member.InBattle = false;
                member.LostAt = 0;
                Lost.Remove(member);
                if (had == 0)
                    foreach (var other in own.Group.Members)
                        if (other != member && other.Connection != 0)
                        {
                            Send(other.Connection, PartyWire.BuildMember(PartyWire.Back, member.Id));
                            back++;
                        }
            }
            var members = own.Group.Members;
            if (members.Count < 2)
                return new Binding(null, back);
            var others = members.Where(item => item != member).Select(item => item.Entry).ToArray();
            var leader = own.Group.Leader == member ? PartyRoster.LeaderIsSelf : others.Select(entry => entry.Id).ToList().IndexOf(own.Group.Leader.Id);
            return new Binding(new PartyRoster.Block(others, members.IndexOf(member), leader), back);
        }
    }

    /// <summary>The registry's one timer runs (a connection that leaves for a battle may leave a mark to be dropped).</summary>
    public static void EnsureTimer() => StartTimer();

    /// <summary>How long the member keeps its place without a connection.</summary>
    private static long GraceOf(Member member) => (long)(member.InBattle ? BattleGrace : LinkGrace).TotalMilliseconds;
}
