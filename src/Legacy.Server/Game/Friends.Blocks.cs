using System.Buffers.Binary;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static partial class Friends
{
    private static bool TryBlocks(GameSessionContext session, ushort opcode, int sequence, ReadOnlySpan<byte> packet,
        IGameRepository repository, out GameProtocolResult result)
    {
        switch (opcode)
        {
            case FriendBlocks.BlockRequest:
                result = Block(session, sequence, packet, repository);
                return true;
            case FriendBlocks.UnblockRequest:
                result = Unblock(session, sequence, packet, repository);
                return true;
            case FriendBlocks.ListRequest:
                result = BlockList(session, sequence, repository);
                return true;
            default:
                result = GameProtocolResult.None;
                return false;
        }
    }

    private static GameProtocolResult Block(GameSessionContext session, int sequence, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        if (packet.Length > FriendBlocks.MaximumRequest || !FriendBlocks.TryNamed(packet[6..], out var name, out var origin))
        {
            Fault($"friends: Game[{session.ConnectionId}] 040F of {packet.Length} bytes is no [seq][name][00][u16]; -304.");
            return BlockRefused(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.NoSuchCharacter);
        }
        if (!FriendStore.Supports(repository))
            return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.BlockRequest, sequence, Unable));
        var own = Key(session);
        NamedCharacter? found;
        BlockOutcome outcome;
        try
        {
            // testing.sameName retail: the origin of the request, or the suffix of the name, tells characters of one name apart.
            var byOrigin = Login.SameName.Retail;
            found = byOrigin ? FriendStore.Named(repository, name, origin) : FriendStore.Named(repository, name);
            var dot = name.LastIndexOf('.');
            if (!byOrigin && found is null && dot > 0)
                found = FriendStore.Named(repository, name[..dot]);
            // testing.characterNames client10: the one open character whose longer stored name the client shows as this one.
            if (Login.CharacterNames.On && found is null) found = TownChat.ShownAs(session.ConnectionId, name, origin, repository);
            if (found is null)
                return BlockRefused(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.NoSuchCharacter);
            if (found.CharacterId == session.CharacterId)
                return BlockRefused(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.CannotBlock);
            outcome = FriendStore.Block(repository, own, new FriendKey(found.AccountId, found.CharacterId), FriendStore.BlockLimit);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 040F: the block list is not written ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.BlockRequest, sequence, Unable));
        }
        switch (outcome)
        {
            case BlockOutcome.AlreadyBlocked:
                return BlockRefused(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.AlreadyBlocked);
            case BlockOutcome.Full:
                return Refuse(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.ListFull);
            case BlockOutcome.UnknownCharacter:
                return BlockRefused(session, FriendBlocks.BlockRequest, sequence, FriendBlocks.NoSuchCharacter);
            case BlockOutcome.Applied:
                break;
            default:
                return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.BlockRequest, sequence, Unable));
        }
        FriendBlocks.Invalidate(session.CharacterId, found.CharacterId);
        CommunicationSettings.FriendsChanged(session.CharacterId, found.CharacterId, friends: false);
        var ended = FriendRequests.Between(session.CharacterId, found.CharacterId);
        foreach (var request in ended)
        {
            Push(request.Asker.Connection, FriendsWire.BuildAnswered(FriendsWire.Refused, request.Target.Body, request.Target.Name, request.Target.Origin));
            Push(request.Target.Connection, FriendsWire.BuildWithdrawn(request.Asker.Body, Retracted));
        }
        // The party invitations between the two end on both sides (6B05 [id][1] to the target, 6B04 to the inviter), after the friend
        // requests and outside the lock of the held blocks.
        var invitations = Party.On ? PartyRegistry.CancelInvitesBetween(session.CharacterId, found.CharacterId) : 0;
        // testing.guild retail: the guild invitations between the two as well (7104, 710D).
        if (Guild.On) invitations += GuildRegistry.EndBetween(session.CharacterId, found.CharacterId);
        Note($"friends: Game[{session.ConnectionId}] block ({ended.Count} request(s) and {invitations} invitation(s) ended).");
        return GameProtocolResult.One(FriendBlocks.BuildDone(FriendBlocks.BlockRequest, sequence, SocialId.Of(found.CharacterId),
            FriendBlocks.AnswerName(found.Name), FriendBlocks.AnswerOrigin(found.Origin)));
    }

    private static GameProtocolResult Unblock(GameSessionContext session, int sequence, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        if (packet.Length < 10 || packet.Length > FriendBlocks.MaximumRequest || !FriendBlocks.TryNamed(packet[10..], out _, out _))
        {
            Fault($"friends: Game[{session.ConnectionId}] 0410 of {packet.Length} bytes is no [seq][id][name][00][u16]; -304.");
            return BlockRefused(session, FriendBlocks.UnblockRequest, sequence, FriendBlocks.NoSuchCharacter);
        }
        var id = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        if (!SocialId.TryCharacter(id, out var blocked) || blocked == session.CharacterId)
            return BlockRefused(session, FriendBlocks.UnblockRequest, sequence, FriendBlocks.NoSuchCharacter);
        if (!FriendStore.Supports(repository))
            return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.UnblockRequest, sequence, 0));
        FriendEntry? row;
        BlockOutcome outcome;
        try
        {
            row = FriendStore.BlocksOf(repository, Key(session)).FirstOrDefault(entry => entry.CharacterId == blocked);
            if (row is null)
                return BlockRefused(session, FriendBlocks.UnblockRequest, sequence, FriendBlocks.NoSuchCharacter);
            outcome = FriendStore.Unblock(repository, Key(session), blocked);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 0410: the block list is not written ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.UnblockRequest, sequence, 0));
        }
        if (outcome == BlockOutcome.Unsupported)
            return GameProtocolResult.One(FriendBlocks.BuildRefused(FriendBlocks.UnblockRequest, sequence, 0));
        if (outcome != BlockOutcome.Applied)
            return BlockRefused(session, FriendBlocks.UnblockRequest, sequence, FriendBlocks.NoSuchCharacter);
        FriendBlocks.Invalidate(session.CharacterId, blocked);
        Note($"friends: Game[{session.ConnectionId}] unblock (1 row).");
        return GameProtocolResult.One(FriendBlocks.BuildDone(FriendBlocks.UnblockRequest, sequence, SocialId.Of(blocked),
            FriendBlocks.AnswerName(row.Name), FriendBlocks.AnswerOrigin(row.Origin)));
    }

    private static GameProtocolResult BlockList(GameSessionContext session, int sequence, IGameRepository repository)
    {
        if (!FriendStore.Supports(repository))
            return GameProtocolResult.One(CityMainCommands.BuildResult(FriendBlocks.ListRequest, sequence, 0));
        IReadOnlyList<FriendEntry> blocks;
        try
        {
            blocks = FriendStore.BlocksOf(repository, Key(session));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fault($"friends: Game[{session.ConnectionId}] 0411: the block list is not read ({exception.GetType().Name}); an empty list.");
            return GameProtocolResult.One(CityMainCommands.BuildResult(FriendBlocks.ListRequest, sequence, 0));
        }
        var rows = blocks.Take(FriendBlocks.ClientRows).Select(entry => FriendsWire.RowOf(entry.CharacterId, entry.Name, entry.Origin)).ToArray();
        Note($"friends: Game[{session.ConnectionId}] block list ({rows.Length} rows).");
        return GameProtocolResult.One(FriendBlocks.BuildList(sequence, rows));
    }

    private static GameProtocolResult BlockRefused(GameSessionContext session, ushort opcode, int sequence, int code)
    {
        Note($"friends: Game[{session.ConnectionId}] 0x{opcode:X4} refused with {code}.");
        return GameProtocolResult.One(FriendBlocks.BuildRefused(opcode, sequence, code));
    }
}
