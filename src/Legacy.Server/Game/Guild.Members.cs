using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The membership: the roster, leaving, disbanding, and what the other members are told of a login, an end of a connection and a deleted
/// character.
/// </summary>
public static partial class Guild
{
    /// <summary>0C05 for the asker's own guild; 0xFFFF1514 for the id of another.</summary>
    private static GameProtocolResult Roster(GameSessionContext session, int sequence, int guildId, IGameRepository repository)
    {
        if (GuildDirectory.Of(repository, session.CharacterId) is not { } seat)
            return Refuse(session, RosterRequest, sequence, NotInGuild);
        if (seat.Guild.Id != guildId)
            return Refuse(session, RosterRequest, sequence, Unable);
        Note($"guild: Game[{session.ConnectionId}] roster of guild {guildId} ({seat.Guild.Members.Count} members).");
        return GameProtocolResult.One(GuildRoster.Build(sequence, seat, repository));
    }

    /// <summary>0C02: the member leaves; 0C02 [seq][0] alone, 710B to the others.</summary>
    private static GameProtocolResult Leave(GameSessionContext session, int sequence, IGameRepository repository)
    {
        if (GuildDirectory.Of(repository, session.CharacterId) is not { } seat)
            return Refuse(session, LeaveRequest, sequence, NotInGuild);
        if (seat.Member.Rank == GuildRules.Master)
            return Refuse(session, LeaveRequest, sequence, Unable);
        // Before the write: nobody may join by the invitation of a member who is leaving.
        GuildRegistry.EndOf(session.CharacterId);
        var left = GuildDirectory.Write(() => GuildStore.Leave(repository, new FriendKey(session.AccountId, session.CharacterId), GuildRules.Wait));
        if (left.Outcome != GuildOutcome.Applied)
            return RefuseWrite(session, LeaveRequest, sequence, left);
        GuildDirectory.Take(repository, left);
        GuildPresence.Forget(session.CharacterId);
        if (GuildTag.On) GuildTag.Show([session.CharacterId]);
        var (name, origin) = GuildWire.LineOf(seat.Member);
        Tell(left.Guild!, session.CharacterId, GuildWire.BuildMemberLeft(name, origin));
        Note($"guild: Game[{session.ConnectionId}] left guild {left.GuildId} ({left.Guild!.Members.Count} members).");
        return GameProtocolResult.One(GuildWire.BuildLeft(sequence));
    }

    /// <summary>0C04 from the Master: the guild ends; 0A04 [seq][0], 7110 and 0C04.</summary>
    private static GameProtocolResult Disband(GameSessionContext session, int sequence, IGameRepository repository)
    {
        if (GuildDirectory.Of(repository, session.CharacterId) is not { } seat)
            return Refuse(session, DisbandRequest, sequence, NotInGuild);
        if (seat.Member.Rank != GuildRules.Master)
            return Refuse(session, DisbandRequest, sequence, Unable);
        var ended = GuildDirectory.Write(() => GuildStore.Disband(repository, new FriendKey(session.AccountId, session.CharacterId), GuildRules.Wait));
        if (ended.Outcome != GuildOutcome.Applied)
            return RefuseWrite(session, DisbandRequest, sequence, ended);
        // The members as they are now: one may have joined since the check.
        var guild = GuildDirectory.Cached(session.CharacterId)?.Guild ?? seat.Guild;
        GuildDirectory.Take(repository, ended);
        var invitations = GuildRegistry.EndGuild(ended.GuildId);
        Tell(guild, session.CharacterId, GuildWire.BuildGuildEnded());
        foreach (var member in guild.Members)
            GuildPresence.Forget(member.CharacterId);
        if (GuildTag.On) GuildTag.Show([.. guild.Members.Select(member => member.CharacterId)]);
        Note($"guild: Game[{session.ConnectionId}] disbanded guild {ended.GuildId} ({guild.Members.Count} members, {invitations} invitation(s) ended).");
        return new GameProtocolResult([new GameOutboundFrame([GuildWire.BuildResult(sequence, 0), GuildWire.BuildDisbandDecided(), GuildWire.BuildDisbanded(sequence),
            GameWireCodec.BuildSceneControlReady()], TimeSpan.Zero)]);
    }

    /// <summary>A write the storage refused although the guild in memory allowed it.</summary>
    private static GameProtocolResult RefuseWrite(GameSessionContext session, ushort opcode, int sequence, GuildResult result) =>
        Refuse(session, opcode, sequence, result.Outcome == GuildOutcome.NotMember ? NotInGuild : Unable);

    /// <summary>The Game connections of the other members that have one, newest per character.</summary>
    private static IEnumerable<long> OnlineOthers(GuildRecord guild, int characterId) =>
        ScenePresence.ConnectionsOfCharacters(guild.Members.Select(member => member.CharacterId).Where(id => id != characterId).ToHashSet()).Values;

    /// <summary>One frame to every other member that has a connection.</summary>
    private static int Tell(GuildRecord guild, int characterId, byte[] packet) =>
        OnlineOthers(guild, characterId).Count(connection => PartyDelivery.Enqueue(connection, packet));

    /// <summary>
    /// The member entered its first town of a connection (<see cref="GuildLogin"/>): 6A53 to the others when it logged in and did not come
    /// back from a battle.
    /// </summary>
    internal static void LoggedIn(GameSessionContext session, GuildDirectory.Seat seat)
    {
        if (!GuildPresence.Arrived(session.CharacterId))
            return;
        var (name, origin) = GuildWire.LineOf(seat.Member);
        var told = Tell(seat.Guild, session.CharacterId, GuildWire.BuildPresence(online: true, SocialId.Of(session.CharacterId), name, origin));
        Note($"guild: Game[{session.ConnectionId}] of guild {seat.Guild.Id} logged in ({told} told).");
    }

    internal static void Ended(GameSessionContext session, bool otherConnection, bool battle)
    {
        ArgumentNullException.ThrowIfNull(session);
        var invitations = GuildRegistry.Closed(session.ConnectionId);
        if (invitations > 0)
            Note($"guild: Game[{session.ConnectionId}] closed ({invitations} invitation(s) ended).");
        if (session.CharacterId <= 0)
            return;
        foreach (var character in GuildPresence.Ended(session.CharacterId, otherConnection, battle))
        {
            if (GuildDirectory.Cached(character) is not { } seat)
                continue;
            var (name, origin) = GuildWire.LineOf(seat.Member);
            var told = Tell(seat.Guild, character, GuildWire.BuildPresence(online: false, SocialId.Of(character), name, origin));
            Note($"guild: a member of guild {seat.Guild.Id} logged out ({told} told).");
        }
    }

    /// <summary>A character was deleted: its membership ended with it.</summary>
    public static void CharacterDeleted(IGameRepository repository, int characterId)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!On)
            return;
        var before = GuildDirectory.Cached(characterId);
        GuildDirectory.Drop(characterId);
        GuildPresence.Forget(characterId);
        if (before is null)
            return;
        GuildRegistry.EndOf(characterId);
        try
        {
            if (GuildDirectory.Guild(repository, before.Guild.Id) is not { } guild || guild.CreatedAt != before.Guild.CreatedAt)
            {
                GuildRegistry.EndGuild(before.Guild.Id);
                Note($"guild: guild {before.Guild.Id} ended with its last character.");
                return;
            }
            var (name, origin) = GuildWire.LineOf(before.Member);
            Tell(guild, characterId, GuildWire.BuildMemberLeft(name, origin));
            var master = guild.Members.First(member => member.Rank == GuildRules.Master);
            if (before.Member.Rank == GuildRules.Master && ScenePresence.ConnectionsOfCharacters(new HashSet<int> { master.CharacterId }).TryGetValue(master.CharacterId, out var connection))
                PartyDelivery.Enqueue(connection, GuildWire.BuildBlock(guild.Id, GuildRules.Master, guild.Name));
            Note($"guild: a character of guild {guild.Id} was deleted ({guild.Members.Count} members" +
                 $"{(before.Member.Rank == GuildRules.Master ? ", another Master" : "")}).");
        }
        catch (Exception exception) when (IsStorageFault(exception))
        {
            Fault($"guild: the guilds are not read after a deletion ({exception.GetType().Name}).");
        }
    }
}
