using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The invitation (<see cref="GuildRegistry"/>).</summary>
public static partial class Guild
{
    private static GameProtocolResult Invite(GameSessionContext session, int sequence, int body, IGameRepository repository)
    {
        if (ScenePresence.PeerInScene(session, body, out var targetSession, out var self) is not { } peer || targetSession is null ||
            self is not { } own || own.SceneKey != peer.SceneKey)
            return Refuse(session, InviteRequest, sequence, NotThere);
        if (peer.CharacterId == session.CharacterId)
            return Refuse(session, InviteRequest, sequence, NotWithThat);
        if (targetSession.PendingSceneKey != 0 || ArenaRoomRegistry.TryFind(targetSession, out _, out _))
            return Refuse(session, InviteRequest, sequence, CannotRespond);
        if (GuildDirectory.Of(repository, session.CharacterId) is not { } seat)
            return Refuse(session, InviteRequest, sequence, NotInGuild);
        if (!GuildRules.MayInvite(seat.Member.Rank))
            return Refuse(session, InviteRequest, sequence, MayNotInvite);
        if (GuildDirectory.Of(repository, peer.CharacterId) is { } other)
            return Refuse(session, InviteRequest, sequence, other.Guild.Id == seat.Guild.Id ? SameGuild : OtherGuild);
        if (seat.Guild.Members.Count >= seat.Guild.Capacity)
            return Refuse(session, InviteRequest, sequence, Full);
        var reader = PeerRecords.Reader(repository);
        var inviterCharacter = reader.GetCharacter(session.AccountId, session.CharacterId);
        var targetCharacter = reader.GetCharacter(peer.AccountId, peer.CharacterId);
        if (inviterCharacter is null)
            return Refuse(session, InviteRequest, sequence, Unable);
        if (targetCharacter is null)
            return Refuse(session, InviteRequest, sequence, NotThere);
        var (camp, targetCamp) = (CityForceRecords.CampOf(inviterCharacter.Force), CityForceRecords.CampOf(targetCharacter.Force));
        if (camp != 0 && targetCamp != 0 && camp != targetCamp)
            return Refuse(session, InviteRequest, sequence, OtherForce);
        var target = new FriendKey(peer.AccountId, peer.CharacterId);
        if (GuildStore.Waits(repository, target, GuildRules.Wait))
            return Refuse(session, InviteRequest, sequence, LeftLately);
        // A block in either direction between the two characters.
        if (Friends.Blocks && FriendBlocks.IsBlockedEither(repository, new FriendKey(session.AccountId, session.CharacterId), target))
            return Refuse(session, InviteRequest, sequence, NotWithThat);
        var (code, invite) = GuildRegistry.TryOpen(SideOf(session.ConnectionId, own.EntityId, inviterCharacter),
            SideOf(peer.ConnectionId, body, targetCharacter), seat.Guild.Id, seat.Guild.CreatedAt, seat.Guild.Name);
        if (invite is null)
            return Refuse(session, InviteRequest, sequence, code);
        // The guild may have ended, or the inviter have lost its rank, between the check and the opening, after its invitations were
        // closed.
        if (GuildDirectory.Cached(session.CharacterId) is not { } still || still.Guild.Id != seat.Guild.Id || !GuildRules.MayInvite(still.Member.Rank))
        {
            GuildRegistry.Withdraw(session.ConnectionId, Retracted);
            return Refuse(session, InviteRequest, sequence, Unable);
        }
        Note($"guild: Game[{session.ConnectionId}] invites Game[{peer.ConnectionId}] to guild {seat.Guild.Id}.");
        return new GameProtocolResult([new GameOutboundFrame([GuildWire.BuildResult(sequence, 0)], TimeSpan.Zero)
        {
            AfterWrite = () => GuildRegistry.Offer(invite),
        }]);
    }

    private static GuildRegistry.Side SideOf(long connection, int body, Character character)
    {
        var (name, origin) = TownChat.LineOf(character);
        return new GuildRegistry.Side(connection, character.AccountId, character.Id, body, PartyWire.Bare(name), origin);
    }

    /// <summary>0C10: the invitation out, if one is open, ends with 7104 to its target.</summary>
    private static GameProtocolResult Withdraw(GameSessionContext session, int sequence, int reason)
    {
        var code = reason == TooFar ? TooFar : 0;
        var invite = GuildRegistry.Withdraw(session.ConnectionId, code == 0 ? Retracted : TooFar);
        Note($"guild: Game[{session.ConnectionId}] {(invite is null ? "withdraws with no open invitation" : $"withdrew its invitation of Game[{invite.Target.Connection}]")}.");
        return One(sequence, code);
    }

    /// <summary>0C11 No: 0A04 [seq][0] always; the invitation, if open, ends with 7103 to its inviter.</summary>
    private static GameProtocolResult Decline(GameSessionContext session, int sequence, int id)
    {
        if (GuildRegistry.Take(session.ConnectionId, id) is { } invite)
        {
            GuildRegistry.Answered(invite, GuildRegistry.Closing(invite));
            Note($"guild: Game[{session.ConnectionId}] declined the invitation of Game[{invite.Inviter.Connection}].");
        }
        return One(sequence, 0);
    }

    /// <summary>0C12 Yes: the storage adds the member while the guild is there and has room.</summary>
    private static GameProtocolResult Accept(GameSessionContext session, int sequence, int id, IGameRepository repository)
    {
        if (GuildRegistry.Take(session.ConnectionId, id) is not { } invite)
        {
            Note($"guild: Game[{session.ConnectionId}] accepts with no open invitation.");
            return One(sequence, 0);
        }
        GuildResult joined;
        try
        {
            GuildDirectory.Of(repository, session.CharacterId);
            joined = GuildDirectory.Write(() => GuildStore.Join(repository, invite.GuildId, invite.GuildCreatedAt,
                new FriendKey(session.AccountId, session.CharacterId), GuildRules.FirstRank, GuildRules.Wait));
        }
        catch
        {
            GuildRegistry.Answered(invite, GuildRegistry.Closing(invite));
            throw;
        }
        if (joined.Outcome != GuildOutcome.Applied)
        {
            GuildRegistry.Answered(invite, GuildRegistry.Closing(invite));
            return Refuse(session, AcceptRequest, sequence, joined.Outcome switch
            {
                GuildOutcome.Full => Full,
                GuildOutcome.AlreadyMember => OtherGuild,
                GuildOutcome.Waiting => LeftLately,
                _ => Unable,
            });
        }
        GuildDirectory.Take(repository, joined);
        GuildPresence.Arrived(session.CharacterId);
        if (GuildTag.On) GuildTag.Show([session.CharacterId]);
        var guild = joined.Guild!;
        var member = guild.Member(session.CharacterId)!;
        // The body names the member at the inviter while both stand in one scene; else its id, a body of nobody.
        var named = ScenePresence.InOneScene(invite.Inviter.Connection, session.ConnectionId) ? invite.Target.Body : invite.Target.Id;
        GuildRegistry.Answered(invite, GuildWire.BuildJoined(named, guild.Name, invite.Target.Name, GameWireCodec.PlayerEntityId));
        var others = OnlineOthers(guild, session.CharacterId).Where(connection => connection != invite.Inviter.Connection).ToArray();
        GuildRegistry.TellJoined(others, GuildWire.BuildJoined(invite.Target.Id, guild.Name, invite.Target.Name, invite.Inviter.Id));
        Note($"guild: Game[{session.ConnectionId}] joined guild {guild.Id} of Game[{invite.Inviter.Connection}] ({guild.Members.Count} members).");
        return new GameProtocolResult([GuildLogin.Frame(session, [GuildWire.BuildResult(sequence, 0)],
            GuildWire.BuildWelcome(guild.Id, member.Rank, guild.Name), new GuildDirectory.Seat(guild, member))]);
    }

    /// <summary>The line of one sweep of the deadlines (the registry's timer).</summary>
    internal static void Expired(int invitations)
    {
        if (invitations > 0)
            Note($"guild: {invitations} invitation(s) past {GuildRules.InviteDeadline.TotalSeconds:0} s closed.");
    }
}
