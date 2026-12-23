namespace Legacy.Server.Game;

/// <summary>The block list's requests while testing.friendBlocks is off under testing.friends retail.</summary>
public static partial class Friends
{
    private static bool BlocksOff(GameSessionContext session, ushort opcode, int sequence, out GameProtocolResult result)
    {
        switch (opcode)
        {
            case FriendBlocks.BlockRequest:
            case FriendBlocks.UnblockRequest:
                Note($"friends: Game[{session.ConnectionId}] 0x{opcode:X4}: the block list is off; -1112 (#243).");
                result = GameProtocolResult.One(FriendBlocks.BuildRefused(opcode, sequence, FriendBlocks.CannotBlock));
                return true;
            case FriendBlocks.ListRequest:
                Note($"friends: Game[{session.ConnectionId}] 0x0411: the block list is off; an empty list.");
                result = GameProtocolResult.One(FriendBlocks.BuildList(sequence, []));
                return true;
            default:
                result = GameProtocolResult.None;
                return false;
        }
    }
}
