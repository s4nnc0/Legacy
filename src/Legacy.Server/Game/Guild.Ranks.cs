using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>Appoint, Dismiss, Expel and Delegate, one member of the roster changing another, whether that one is online or not.</summary>
public static partial class Guild
{
    private static GameProtocolResult Change(GameSessionContext session, ushort opcode, int sequence, int id, GuildStep step, byte rank,
        IGameRepository repository)
    {
        if (GuildDirectory.Of(repository, session.CharacterId) is not { } seat)
            return Refuse(session, opcode, sequence, NotInGuild);
        // An id that is no character's (the own body 0x100 as well) names nobody.
        SocialId.TryCharacter(id, out var target);
        var before = seat.Guild.Member(target);
        // The rights by the guild in memory; the storage decides again on the guild it holds.
        if (GuildLedger.Member([seat.Guild], session.CharacterId, target, step, rank) is { Outcome: not GuildOutcome.Applied } refused)
            return Refuse(session, opcode, sequence, CodeOf(refused.Outcome));
        var changed = GuildDirectory.Write(() => GuildStore.Change(repository, new FriendKey(session.AccountId, session.CharacterId), target, step, rank,
            GuildRules.Wait));
        if (changed.Outcome != GuildOutcome.Applied)
            return Refuse(session, opcode, sequence, CodeOf(changed.Outcome));
        GuildDirectory.Take(repository, changed);
        var guild = changed.Guild!;
        var (name, origin) = GuildWire.LineOf(before!);
        byte now = 0;
        if (step == GuildStep.Expel)
        {
            GuildPresence.Forget(target);
            Concerns(target, GuildWire.BuildExpelled(GameWireCodec.PlayerEntityId, name, origin), 0, 0);
            var line = GuildWire.BuildExpelled(id, name, origin);
            foreach (var connection in OnlineOthers(guild, session.CharacterId))
                PartyDelivery.Enqueue(connection, line);
            if (GuildTag.On) GuildTag.Show([target]);
        }
        else
        {
            now = GuildRules.RankAt(guild.Member(target)!, GuildRules.Now());
            Concerns(target, step switch
            {
                GuildStep.Appoint => GuildWire.BuildAppointed(now),
                GuildStep.Dismiss => GuildWire.BuildDismissed(),
                _ => GuildWire.BuildNewMaster(GuildWire.LineOf(seat.Member).Name),
            }, guild.Id, now);
        }
        // Behind the frame of the rank: 710A leaves the invite task running, 710D ends it.
        if (!GuildRules.MayInvite(now))
            GuildRegistry.EndOf(target);
        Note($"guild: Game[{session.ConnectionId}] {step} of a member of guild {guild.Id} (rank {before!.Rank} to {now}, {guild.Members.Count} members).");
        return step switch
        {
            GuildStep.Expel => new GameProtocolResult([new GameOutboundFrame([GuildWire.BuildResult(sequence, 0), GuildWire.BuildExpelDecided(),
                GuildWire.BuildExpelDone(sequence), GameWireCodec.BuildSceneControlReady()], TimeSpan.Zero)]),
            // The client makes its own rank 2 of this answer, so it is compared with the guild after the write as a block is.
            GuildStep.Delegate => new GameProtocolResult([GuildLogin.Frame(session, [], GuildWire.BuildDelegated(sequence),
                new GuildDirectory.Seat(guild, guild.Member(session.CharacterId)!))]),
            _ => One(sequence, 0),
        };
    }

    /// <summary>What the client says of a change that is refused.</summary>
    private static int CodeOf(GuildOutcome outcome) => outcome switch
    {
        GuildOutcome.NotMember => NotInGuild,
        GuildOutcome.NoRight => NoAuthority,
        GuildOutcome.NotThatMember => NotWithThat,
        _ => Unable,
    };

    /// <summary>The frame that gives the member concerned its new guild and rank (0, 0: none).</summary>
    private static void Concerns(int character, byte[] packet, int guild, byte rank)
    {
        if (!ScenePresence.ConnectionsOfCharacters(new HashSet<int> { character }).TryGetValue(character, out var connection))
            return;
        PartyDelivery.Enqueue(connection, packet);
        var now = GuildDirectory.Cached(character);
        if ((now?.Guild.Id ?? 0) != guild || (now?.Member.Rank ?? 0) != rank)
            PartyDelivery.Enqueue(connection, GuildLogin.BlockOf(now));
    }
}
