using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The War Council a confirmed Campaign opens.</summary>
public static class CampaignCouncilProtocol
{
    /// <summary>Scene type 0x1B in the key convention of the QUEST room (0x0003021A) and Results (0x0003021D).</summary>
    public const int CouncilSceneKey = 0x0003021B;

    private sealed class Admission(WorldSnapshot world, int account, int character, uint campaign, int sourceScene,
        SceneSpawn sourceSpawn)
    {
        public WorldSnapshot World { get; } = world;
        public int Account { get; } = account;
        public int Character { get; } = character;
        public uint Campaign { get; } = campaign;
        public int SourceScene { get; } = sourceScene;
        public SceneSpawn SourceSpawn { get; } = sourceSpawn;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Admission> Admissions = new();

    /// <summary>
    /// Stages the War Council for a confirmed Campaign and returns its 680B, or null when the council scene is not configured (the task
    /// then simply closes in town).
    /// </summary>
    public static byte[]? TryAdmit(GameSessionContext session, WorldSnapshot world, CampaignEvent campaign)
    {
        if (campaign.Council is null || !world.TryGetScene(CouncilSceneKey, out var council) ||
            council.Kind != SceneKind.NativeBattleRoom || session.PendingSceneKey != 0)
            return null;
        var returnSpawn = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
        Admissions.AddOrUpdate(session, new Admission(world, session.AccountId, session.CharacterId, campaign.Id,
            session.CurrentSceneKey, returnSpawn));
        Stage(session, council, council.Spawn);
        return GameWireCodec.BuildSceneTransition(council);
    }

    /// <summary>The Game-sync of the council scene is accepted only for an admitted session.</summary>
    public static bool Admits(GameSessionContext session, int sceneKey) =>
        sceneKey == CouncilSceneKey && Admissions.TryGetValue(session, out var admission) &&
        admission.Account == session.AccountId && admission.Character == session.CharacterId;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            session.CurrentSceneKey != CouncilSceneKey || session.PendingSceneKey != 0 ||
            !Admissions.TryGetValue(session, out var admission) || !ReferenceEquals(admission.World, world) ||
            admission.Account != session.AccountId || admission.Character != session.CharacterId)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        switch (opcode)
        {
            case CampaignCouncilWireCodec.DataRequest when packet.Length == 14:
            {
                var requested = BinaryPrimitives.ReadUInt32BigEndian(packet[6..]);
                var clientCharacter = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
                if (requested == admission.Campaign && CampaignEntry.World.TryFind(requested, out var campaign) &&
                    campaign.Council is not null)
                {
                    result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildData(sequence, campaign, 1));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] War Council of Campaign {campaign.Id}: battlefield " +
                        $"{campaign.Battlefield}, tactical map {campaign.Council.TacticalMap}, Force {campaign.FirstForce} vs " +
                        $"{campaign.SecondForce}; client character field {clientCharacter} (session {session.CharacterId}).");
                }
                else
                {
                    result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildEnded(sequence));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] War Council request for Campaign {requested}: ended.");
                }
                return true;
            }
            case CampaignCouncilWireCodec.RoomListRequest when packet.Length == 21 && IsCampaignTask(packet):
                result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildEmptyRoomList(sequence));
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council front {packet[20]}: no room at this battlefront.");
                return true;
            case CampaignCouncilWireCodec.RoomCreateRequest when packet.Length >= 15 && IsCampaignTask(packet):
                result = GameProtocolResult.One(Create(session, packet, world, repository, admission, sequence));
                return true;
            case CampaignCouncilWireCodec.RoomJoinRequest when packet.Length == 18 && IsCampaignTask(packet):
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[13..]);
                var room = CampaignRoomProtocol.TryJoin(session, world, handle);
                if (room is null)
                {
                    result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildRoomRefusal(opcode, sequence));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] War Council 0805 room {handle}: no such room (0xFFFF1079).");
                    return true;
                }
                // Separate frames, as 1702 and its 680B.
                result = new GameProtocolResult([
                    GameOutboundFrame.One(CampaignRoomWireCodec.BuildJoin(sequence)), GameOutboundFrame.One(room)]);
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council 0805 room {handle}: entering the battle room.");
                return true;
            }
            case CampaignCouncilWireCodec.RankingRequest when packet.Length == 10:
                result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildBattlefieldRanking(sequence));
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council ranking {BinaryPrimitives.ReadUInt32BigEndian(packet[6..])}: 41 empty battlefield records.");
                return true;
            case CampaignCouncilWireCodec.RankingListRequest when packet.Length == 10:
                result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildRankingLists(sequence));
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council ranking lists: four empty lists.");
                return true;
            case CampaignCouncilWireCodec.CancelRequest when packet.Length == 14:
                result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildCancel(sequence));
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council cancel (client character field " +
                    $"{BinaryPrimitives.ReadInt32BigEndian(packet[6..])}, leader {BinaryPrimitives.ReadInt32BigEndian(packet[10..])}).");
                return true;
            case CampaignCouncilWireCodec.LeaveRequest when packet.Length == 6:
            {
                Admissions.Remove(session);
                CityNpcMenus.Forget(session);
                if (!world.TryGetScene(admission.SourceScene, out var town))
                {
                    result = GameProtocolResult.One(CampaignCouncilWireCodec.BuildLeave(sequence));
                    ConsoleLog.Warning($"Game[{session.ConnectionId}] War Council left, but town 0x{admission.SourceScene:X8} is not configured.");
                    return true;
                }
                Stage(session, town, admission.SourceSpawn);
                result = new GameProtocolResult([GameOutboundFrame.One(CampaignCouncilWireCodec.BuildLeave(sequence)),
                    GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(town))]);
                ConsoleLog.Info($"Game[{session.ConnectionId}] War Council of Campaign {admission.Campaign} left; returning to 0x{town.Key:X8}.");
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>0803 of the council: envelope, u16 length, the 207-byte configuration.</summary>
    private static byte[] Create(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, Admission admission, int sequence)
    {
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        var side = -1;
        var refusal = "no such Campaign";
        if (CampaignEntry.World.TryFind(admission.Campaign, out var campaign))
        {
            side = force != 0 && force == campaign.FirstForce ? 0 : force != 0 && force == campaign.SecondForce ? 1 : -1;
            refusal = side < 0 ? "Force of neither side" : packet.Length != 15 + length ? "length" : "";
        }
        if (refusal.Length != 0 ||
            !CampaignRoomProtocol.TryCreate(session, world, campaign, side, packet.Slice(15, length), out var room, out refusal))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] War Council 0803 refused (0xFFFF1079): Force {force}, side {side}, " +
                $"configuration {length} bytes: {refusal}.");
            return CampaignCouncilWireCodec.BuildRoomRefusal(CampaignCouncilWireCodec.RoomCreateRequest, sequence);
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] War Council 0803: room {room.Handle} for Campaign {room.Campaign}, " +
            $"front {room.Front}, side {room.Side} (Force {force}).");
        return CampaignRoomWireCodec.BuildCreate(sequence, room.Handle);
    }

    private static bool IsCampaignTask(ReadOnlySpan<byte> packet) =>
        BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == CityNpcMenus.Campaign;

    internal static void Stage(GameSessionContext session, Scene scene, SceneSpawn spawn)
    {
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = scene.Key;
        session.PendingSpawn = spawn;
    }

    internal static void Reset(GameSessionContext session) => Admissions.Remove(session);

    /// <summary>The town the council was entered from (where Leave returns), or 0.</summary>
    internal static bool TryGetSource(GameSessionContext session, out int scene, out SceneSpawn? spawn)
    {
        scene = 0;
        spawn = null;
        if (!Admissions.TryGetValue(session, out var admission))
            return false;
        scene = admission.SourceScene;
        spawn = admission.SourceSpawn;
        return true;
    }

    /// <summary>Back into the War Council of a Campaign after its battle (Results -> Quit).</summary>
    internal static byte[]? TryReadmit(GameSessionContext session, WorldSnapshot world, CampaignEvent campaign,
        int returnScene, SceneSpawn? returnSpawn)
    {
        if (campaign.Council is null || !world.TryGetScene(CouncilSceneKey, out var council) ||
            council.Kind != SceneKind.NativeBattleRoom || session.PendingSceneKey != 0 ||
            returnScene == 0 || !world.TryGetScene(returnScene, out var town))
            return null;
        Admissions.AddOrUpdate(session, new Admission(world, session.AccountId, session.CharacterId, campaign.Id,
            returnScene, returnSpawn ?? town.Spawn));
        Stage(session, council, council.Spawn);
        return GameWireCodec.BuildSceneTransition(council);
    }
}
