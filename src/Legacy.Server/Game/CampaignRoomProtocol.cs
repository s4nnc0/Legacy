using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The room of a War Council front (application 9, mode 5).</summary>
public static class CampaignRoomProtocol
{
    /// <summary>Scene type 0x1A: application 9, the key of the QUEST room.</summary>
    public const int RoomSceneKey = 0x0003021A;

    public enum Phase { Created, Joined, Described, LaunchScheduled, Leaving }

    public sealed class Room(WorldSnapshot world, int account, int character, int handle, uint campaign, int side,
        byte front, byte[] configuration, CampaignBattlePlan? plan)
    {
        public WorldSnapshot World { get; } = world;
        public int Account { get; } = account;
        public int Character { get; } = character;
        public int Handle { get; } = handle;
        public uint Campaign { get; } = campaign;
        public int Side { get; } = side;
        public byte Front { get; } = front;
        public byte[] Configuration { get; } = configuration;
        /// <summary>The battle this room leads to; null when the melee layouts are not loaded.</summary>
        public CampaignBattlePlan? Plan { get; } = plan;
        public Phase Phase { get; set; } = Phase.Created;
        public long Generation { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Room> Rooms = new();
    private static int _nextHandle = 0x00C00000;
    private static long _nextGeneration;
    private static CampaignMeleeLayouts _layouts = CampaignMeleeLayouts.Empty;

    /// <summary>The authored melee layouts of the client (LoadData/0002/0100.bin), loaded once at start.</summary>
    public static void UseLayouts(CampaignMeleeLayouts layouts) => _layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));

    /// <summary>The layouts loaded at start (the Arena reads its map 17 participants from them).</summary>
    internal static CampaignMeleeLayouts Layouts => _layouts;

    /// <summary>The map of a battlefield's battles.</summary>
    public static byte MapFor(byte battlefield) => battlefield switch
    {
        CampaignWorld.LingLing => 7,
        CampaignWorld.RuXuKou => 12,
        CampaignWorld.ChangBan => 0,
        _ => (byte)(battlefield % CampaignMeleeLayouts.MapCount),
    };

    /// <summary>Victory condition 0, the melee type the room shows.</summary>
    public const byte Variant = 0;

    /// <summary>18 minutes, the limit the room shows.</summary>
    public const int TimeLimitSeconds = 18 * 60;

    /// <summary>0803 of the council: a room for the leader's side at the chosen front.</summary>
    public static bool TryCreate(GameSessionContext session, WorldSnapshot world, CampaignEvent campaign, int side,
        ReadOnlySpan<byte> configuration, out Room room, out string refusal)
    {
        room = null!;
        refusal = "";
        if (!CampaignRoomWireCodec.TryReadRequest(configuration, out var request))
        {
            refusal = $"configuration of {configuration.Length} bytes";
            return false;
        }
        var own = side == 0 ? campaign.FirstForce : campaign.SecondForce;
        if (CampaignForces.Camps) request = CampaignForces.AsWorld(request, own);
        if (request.Mode != CampaignRoomWireCodec.CampaignMode || request.Campaign != campaign.Id ||
            request.Battlefield != campaign.Battlefield || request.Front >= CampaignCouncil.FrontCount ||
            request.OwnForce != own)
        {
            refusal = $"mode {request.Mode}, Campaign {request.Campaign}, battlefield {request.Battlefield}, " +
                      $"front {request.Front}, Force {request.OwnForce}";
            return false;
        }
        var handle = Interlocked.Increment(ref _nextHandle);
        // testing.campaignMaps pool: one draw for the room; everything after it reads the plan's map (Game/CampaignMaps.cs).
        var map = CampaignMaps.On ? CampaignMaps.Pick(session.ConnectionId, campaign.Battlefield, handle, _layouts) : MapFor(campaign.Battlefield);
        CampaignBattlePlan? plan = null;
        var participants = new List<CampaignMeleeObject>(CampaignBattlePlan.ParticipantCount);
        for (var index = 0; index < CampaignBattlePlan.ParticipantCount; index++)
            if (_layouts.TryGetParticipant(map, Variant, CampaignBattlePlan.TeamOf(index), index / 2, out var participant))
                participants.Add(participant);
        if (participants.Count == CampaignBattlePlan.ParticipantCount)
        {
            if (!_layouts.TryGetBases(map, Variant, out var bases))
                bases = [];
            CampaignCouncilProtocol.TryGetSource(session, out var returnScene, out var returnSpawn);
            plan = new CampaignBattlePlan(campaign.Id, campaign.Battlefield, request.Front, side, own,
                side == 0 ? campaign.SecondForce : campaign.FirstForce, map, Variant, participants, TimeLimitSeconds)
            {
                Bases = bases,
                Sources = CampaignNpcPlanner.Plan(_layouts, map, Variant, bases),
                ReturnScene = returnScene,
                ReturnSpawn = returnSpawn,
            };
            // testing.spirits campaign: the generals of the front (Battle/SpiritCampaign.cs).
            if (SpiritCampaign.On)
            {
                plan = SpiritCampaign.WithGenerals(plan, _layouts);
                ConsoleLog.Info($"Game[{session.ConnectionId}] {SpiritCampaign.RoomLine(plan)}");
            }
        }
        room = new Room(world, session.AccountId, session.CharacterId, handle, campaign.Id, side, request.Front,
            CampaignRoomWireCodec.BuildConfiguration(configuration, campaign, side, request.Front, map, Variant), plan);
        if (CampaignMaps.On) CampaignMaps.Hide(room.Configuration);
        Rooms.AddOrUpdate(session, room);
        return true;
    }

    /// <summary>0805 of the room just created: stages the room scene and returns its 680B, or null.</summary>
    public static byte[]? TryJoin(GameSessionContext session, WorldSnapshot world, int handle)
    {
        if (!Rooms.TryGetValue(session, out var room) || room.Handle != handle || room.Phase != Phase.Created ||
            !ReferenceEquals(room.World, world) || room.Account != session.AccountId || room.Character != session.CharacterId ||
            session.PendingSceneKey != 0 || !world.TryGetScene(RoomSceneKey, out var scene) || scene.Kind != SceneKind.QuestRoom)
            return null;
        room.Phase = Phase.Joined;
        CampaignCouncilProtocol.Stage(session, scene, scene.Spawn);
        return GameWireCodec.BuildSceneTransition(scene);
    }

    public static bool Admits(GameSessionContext session, int sceneKey) =>
        sceneKey == RoomSceneKey && Rooms.TryGetValue(session, out var room) && room.Phase != Phase.Created &&
        room.Account == session.AccountId && room.Character == session.CharacterId;

    public static bool TryGet(GameSessionContext session, out Room room) => Rooms.TryGetValue(session, out room!);

    /// <summary>Starts the launch of the room's battle: a new generation for its Battle admission.</summary>
    public static long BeginLaunch(Room room)
    {
        room.Generation = Interlocked.Increment(ref _nextGeneration);
        room.Phase = Phase.LaunchScheduled;
        return room.Generation;
    }

    public static void CancelLaunch(Room room)
    {
        if (room.Phase == Phase.LaunchScheduled) room.Phase = Phase.Described;
    }

    public static bool IsLaunchCurrent(GameSessionContext session, Room room, long generation) =>
        Rooms.TryGetValue(session, out var current) && ReferenceEquals(current, room) &&
        room.Phase == Phase.LaunchScheduled && room.Generation == generation;

    /// <summary>The Game connection that armed a Campaign battle (GameConnectionRegistry for its Battle login).</summary>
    public static bool MatchesLaunch(GameSessionContext session, BattleAdmission admission) =>
        Rooms.TryGetValue(session, out var room) && room.Phase == Phase.LaunchScheduled &&
        room.Handle == admission.RoomId && room.Generation == admission.Generation &&
        room.Account == admission.AccountId && room.Character == admission.CharacterId;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            session.CurrentSceneKey != RoomSceneKey || session.PendingSceneKey != 0 ||
            !Rooms.TryGetValue(session, out var room) || !ReferenceEquals(room.World, world) ||
            room.Account != session.AccountId || room.Character != session.CharacterId || room.Phase == Phase.Created)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        switch (opcode)
        {
            case GameOpcode.QuestRoomDescriptor when packet.Length == 10:
            case GameOpcode.QuestRoomLoadout when packet.Length == 10:
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var character = repository.GetCharacter(session.AccountId, session.CharacterId);
                if (handle != room.Handle || character is null)
                {
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, -1));
                    return true;
                }
                if (opcode == GameOpcode.QuestRoomDescriptor)
                {
                    room.Phase = Phase.Described;
                    if (CampaignForces.Camps) result = GameProtocolResult.One(CampaignRoomWireCodec.BuildDescriptor(sequence, handle, character, CampaignForces.ForClient(room.Configuration))); else
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildDescriptor(sequence, handle, character, room.Configuration));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign {room.Campaign} room {handle}: front {room.Front}, " +
                        $"side {room.Side}, one player, 4 + 4 places, 03:00; " + (room.Plan is { } plan
                            ? $"battle on map {plan.Map}, variant {plan.Variant}, player object {plan.Player.ObjectId} at " +
                              $"{plan.Player.X}/{plan.Player.Z} heading {plan.Player.Heading}, {plan.Sources.Count} NPC groups " +
                              $"({plan.Sources.Count(group => group.Base < 0)} field, {plan.Sources.Count(group => group.Base >= 0)} " +
                              $"garrison), {plan.Bases.Count} bases [" + string.Join(", ", plan.Bases.Select(item =>
                                  $"{item.Index}: type {item.Type} owner {item.Owner} cell {item.CellX}/{item.CellZ}")) + "]."
                            : "no melee layout, no battle."));
                }
                else
                {
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildLoadout(sequence, handle, character));
                }
                return true;
            }
            case GameOpcode.QuestRoomLeave when packet.Length == 16:
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var client = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
                var accepted = handle == room.Handle && room.Phase is not (Phase.Leaving or Phase.LaunchScheduled);
                if (accepted) room.Phase = Phase.Leaving;
                result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, accepted ? 0 : -1));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {handle} leave (client character field {client}, " +
                    $"reason {packet[15]}): {(accepted ? "accepted" : "refused")}.");
                return true;
            }
            case GameOpcode.QuestRoomClose when packet.Length == 7:
            {
                if (room.Phase != Phase.Leaving || !world.TryGetScene(CampaignCouncilProtocol.CouncilSceneKey, out var council))
                {
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, -1));
                    return true;
                }
                Rooms.Remove(session);
                CampaignCouncilProtocol.Stage(session, council, council.Spawn);
                result = new GameProtocolResult([
                    GameOutboundFrame.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence)),
                    GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(council))]);
                ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} closed; back to the War Council of Campaign {room.Campaign}.");
                return true;
            }
            default:
                return false;
        }
    }

    internal static void Reset(GameSessionContext session) => Rooms.Remove(session);
}
