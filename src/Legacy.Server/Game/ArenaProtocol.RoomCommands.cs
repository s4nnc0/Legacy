using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The server's part of <see cref="RoomCommands"/>: 0812 of a leader, the packets of a player who was removed until it is back in its town,
/// and the 1201 that Back sends.
/// </summary>
public static partial class ArenaProtocol
{
    private static readonly Phase[] FirstList = [Phase.Described];

    /// <summary>The states of the Marshal's task that send 1201: 0 after 0801 and 5, the open room list.</summary>
    private static readonly Phase[] AnyList = [Phase.Described, Phase.Listed, Phase.Selected];

    /// <summary>The entry phases a request for the battlefields is answered in.</summary>
    private static Phase[] BattlefieldPhases(PvpKind kind) => RoomCommands.On && kind == PvpKind.Melee ? AnyList : FirstList;

    /// <summary>A player who was forced to leave, as the 6D0D of the others names it.</summary>
    private sealed record RemovedPlayer(long Leader, int PeerId, ushort Origin, string Name);

    /// <summary>
    /// The room part of a room push for one recipient: 6D03, or, when a player was forced to leave, 6D0D with the same room for everyone
    /// but the leader, whose text comes with its 0812.
    /// </summary>
    private static byte[] BuildRoomPart(int room, byte kind, long recipient, RemovedPlayer? removed, byte[] descriptor) =>
        removed is null || removed.Leader == recipient ? ArenaWireCodec.BuildRoomUpdate(kind, descriptor)
            : RoomCommandsWire.BuildRemovedPush(room, removed.PeerId, removed.Origin, removed.Name, descriptor);

    /// <summary>Every 0812, only under testing.roomCommands retail.</summary>
    private static bool TryForceToLeave(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!RoomCommandsWire.TryReadRemove(packet, out var handle, out var character))
            return false;
        result = GameProtocolResult.One(ForceToLeave(session, sequence, handle, character, repository));
        return true;
    }

    private static byte[] ForceToLeave(GameSessionContext session, int sequence, int handle, int character, IGameRepository repository)
    {
        var outcome = ArenaRoomRegistry.Remove(session, handle, character, RoomCommands.Clock(), out var room, out var gone, out var way);
        if (outcome != ArenaRoomRegistry.RemoveOutcome.Removed || room is null || gone is null || way is null)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] 0812 for room 0x{handle:X8}, player 0x{character:X}: refused ({outcome}).");
            return RoomCommandsWire.BuildRefused(sequence);
        }
        ScheduleSendBack(way);
        var who = PeerRecords.Reader(repository).GetCharacter(gone.Account, gone.Character);
        var name = Login.CharacterNames.Wire(who?.Name ?? "");
        var origin = FriendBlocks.AnswerOrigin(who?.Origin ?? 0);
        ScenePresence.TryPush(gone.ConnectionId,
            [RoomCommandsWire.BuildRemovedPush(room.Id, GameWireCodec.PlayerEntityId, origin, name, [])], null);
        PushRoom(room, 0, ArenaWireCodec.RoomLeft, repository, false, new RemovedPlayer(session.ConnectionId, gone.PeerId, origin, name));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {KindOf(room).Name} room 0x{room.Id:X8}: team {gone.Team} slot {gone.Slot} " +
            $"(Game[{gone.ConnectionId}]) forced to leave by the first seat of its team.");
        return RoomCommandsWire.BuildRemoved(sequence, room.Id, gone.PeerId, origin, name);
    }

    /// <summary>A packet of a player who was removed, still in the room scene and in no room.</summary>
    private static bool TryRemovedPlayer(GameSessionContext session, ReadOnlySpan<byte> packet, ushort opcode, int sequence,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!ArenaRoomRegistry.TryRemoval(session, out var way))
            return false;
        if (session.CurrentSceneKey != RoomSceneKey || session.AccountId != way.Account || session.CharacterId != way.Character)
        {
            ArenaRoomRegistry.ForgetRemoval(session);
            return false;
        }
        if (way.TryStage())
            CampaignCouncilProtocol.Stage(session, way.Town, way.Spawn);
        var request = (GameOpcode)opcode;
        if (request == GameOpcode.QuestRoomClose && packet.Length == 7)
        {
            var frames = new List<GameOutboundFrame>(2) { GameOutboundFrame.One(CampaignRoomWireCodec.BuildAcknowledgement(request, sequence)) };
            if (way.TryReturn())
            {
                CampaignCouncilProtocol.Stage(session, way.Town, way.Spawn);
                frames.Add(GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(way.Town)));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Arena room 0x{way.Room.Id:X8} left after a removal; back to town 0x{way.Town.Key:X8}.");
            }
            result = new GameProtocolResult(frames);
            return true;
        }
        if (request == GameOpcode.QuestRoomLoadout && packet.Length == 10)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] 0x{opcode:X4} after a removal from room 0x{way.Room.Id:X8}: no answer.");
            return true;
        }
        var refusal = request switch
        {
            GameOpcode.QuestRoomDescriptor when packet.Length == 10 =>
                CampaignRoomWireCodec.BuildAcknowledgement(request, sequence, -1),
            GameOpcode.QuestRoomLeave when packet.Length == 16 => CampaignRoomWireCodec.BuildAcknowledgement(request, sequence, -1),
            GameOpcode.QuestRoomReady when packet.Length == 11 => ArenaWireCodec.BuildReady(sequence,
                BinaryPrimitives.ReadInt32BigEndian(packet[6..]), -1, ArenaWireCodec.WaitingTimer, false, new bool[ArenaWireCodec.TeamCapacity]),
            _ => null,
        };
        if (refusal is null)
            return false;
        ConsoleLog.Info($"Game[{session.ConnectionId}] 0x{opcode:X4} after a removal from room 0x{way.Room.Id:X8}: refused.");
        result = GameProtocolResult.One(refusal);
        return true;
    }

    /// <summary>One wait per removal (at most one removal of a leader in <see cref="RoomCommands.RemovalMilliseconds"/>).</summary>
    private static void ScheduleSendBack(ArenaRoomRegistry.Removal way) => _ = Task.Run(async () =>
    {
        await Task.Delay(RoomCommands.Wait);
        try
        {
            SendBack(way);
        }
        catch (Exception exception)
        {
            LastChance.Warning($"Game[{way.Session.ConnectionId}] not sent back to its town after a removal: {exception.Message}");
        }
    });

    /// <summary>The player who was removed sent no 080D: the server sends the town's 680B itself.</summary>
    internal static bool SendBack(ArenaRoomRegistry.Removal way)
    {
        ArgumentNullException.ThrowIfNull(way);
        if (!ScenePresence.IsAttached(way.Session.ConnectionId) || !way.TrySendBack())
            return false;
        ScenePresence.TryPush(way.Session.ConnectionId, [GameWireCodec.BuildSceneTransition(way.Town)], null);
        ConsoleLog.Info($"Game[{way.Session.ConnectionId}] no 080D after a removal from room 0x{way.Room.Id:X8}; sent to town 0x{way.Town.Key:X8}.");
        return true;
    }
}
