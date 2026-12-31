using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static partial class ArenaProtocol
{
    public const int RoomSceneKey = CampaignRoomProtocol.RoomSceneKey;

    private enum Phase { Described, Listed, Selected, Created }

    private sealed class Entry(WorldSnapshot world, int account, int character, int scene, int target, byte mode,
        SceneSpawn spawn, PvpKind kind)
    {
        public WorldSnapshot World { get; } = world;
        public int Account { get; } = account;
        public int Character { get; } = character;
        public int Scene { get; } = scene;
        public int Target { get; } = target;
        public byte Mode { get; } = mode;
        public SceneSpawn Spawn { get; } = spawn;
        public PvpKind Kind { get; } = kind;
        public byte Force { get; set; }
        public IReadOnlyList<(byte Battlefield, byte Enemy)> Offered { get; set; } = [];
        public Phase Phase { get; set; } = Phase.Described;
        public int Room { get; set; }

        /// <summary>An entry of the Melee Receptionist's Quick Melee (task 333) rather than of the kind's own row.</summary>
        public bool Quick { get; init; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Entry> Entries = new();
    private static readonly ConcurrentDictionary<(int Room, long Generation), (long Connection, int Account, int Character)[]> Launched = new();
    private static BattleHandoffRegistry? _handoffs;
    private static BattlePresentation? _presentation;

    /// <summary>The Battle handoffs and endpoint a launched room hands its players to (set once at start).</summary>
    public static void UseBattle(BattleHandoffRegistry handoffs, BattlePresentation presentation)
    {
        _handoffs = handoffs ?? throw new ArgumentNullException(nameof(handoffs));
        _presentation = presentation ?? throw new ArgumentNullException(nameof(presentation));
    }

    /// <summary>The Game connection whose Battle login this is: a player of a launched Arena room.</summary>
    public static bool MatchesLaunch(GameSessionContext session, BattleAdmission admission) =>
        Launched.TryGetValue((admission.RoomId, admission.Generation), out var players) &&
        players.Contains((session.ConnectionId, session.AccountId, session.CharacterId)) &&
        admission.SourceConnectionId == session.ConnectionId && admission.AccountId == session.AccountId &&
        admission.CharacterId == session.CharacterId;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArenaRoomSweeper.Start(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        // testing.roomCommands retail: 0812 Force to leave (RoomCommands); off.
        if (RoomCommands.On && TryForceToLeave(session, packet, sequence, repository, out result)) return true;
        if (session.CurrentSceneKey == RoomSceneKey && session.PendingSceneKey == 0 &&
            ArenaRoomRegistry.TryFind(session, out var room, out var member) && ReferenceEquals(room.World, world))
            return TryRoom(session, packet, (GameOpcode)opcode, sequence, repository, room, member, out result) ||
                RefuseOrphanPreparation(session, packet, opcode, sequence, out result);
        // testing.roomCommands retail: in no room, a player who was forced to leave (RoomCommands); off.
        if (RoomCommands.On && TryRemovedPlayer(session, packet, opcode, sequence, out result)) return true;
        if (RefuseOrphanPreparation(session, packet, opcode, sequence, out result))
            return true;
        if (opcode == ArenaWireCodec.RoomPageRequest)
            return TryPage(session, packet, world, repository, sequence, out result);
        if (opcode == ConfrontWireCodec.MockMapsRequest && packet.Length == 6)
            return TryMockMaps(session, world, repository, sequence, out result);
        if (TryQuickMelee(session, packet, world, repository, opcode, sequence, out result))
            return true;
        if (packet.Length < ArenaWireCodec.RequestEnvelopeLength ||
            PvpKind.ForTask(BinaryPrimitives.ReadUInt16BigEndian(packet[6..])) is not { } kind)
            return false;
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var entryOpcode = kind.IsArena ? ArenaWireCodec.EntryRequest : ConfrontWireCodec.EntryRequest;
        return opcode switch
        {
            _ when opcode == entryOpcode && packet.Length == 13 =>
                TryDescribe(session, world, repository, kind, sequence, mode, target, out result),
            ArenaWireCodec.BattlefieldRequest when kind.IsArena && packet.Length == 13 =>
                Battlefields(session, world, repository, kind, sequence, mode, target, out result),
            ConfrontWireCodec.BattlefieldRequest when kind == PvpKind.Melee && packet.Length == 14 &&
                packet[13] == ConfrontWireCodec.BattlefieldRequestTail =>
                Battlefields(session, world, repository, kind, sequence, mode, target, out result),
            ArenaWireCodec.RoomIdsRequest when packet.Length == 17 =>
                RoomIds(session, world, kind, sequence, mode, target, packet[13],
                    BinaryPrimitives.ReadUInt16BigEndian(packet[14..]), packet[16], out result),
            ArenaWireCodec.TierProbeRequest when packet.Length == 18 =>
                Probe(session, world, kind, sequence, mode, target, BinaryPrimitives.ReadInt32BigEndian(packet[13..]),
                    packet[17], out result),
            ArenaWireCodec.CreateRequest when packet.Length >= 15 =>
                Create(session, world, kind, packet, sequence, mode, target, out result),
            ArenaWireCodec.JoinRequest when packet.Length == 18 =>
                Join(session, world, repository, kind, sequence, mode, target, BinaryPrimitives.ReadInt32BigEndian(packet[13..]),
                    packet[17], out result),
            ObserveRequest when !kind.IsArena && packet.Length == 18 =>
                Observe(session, kind, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[13..]), out result),
            _ => false,
        };
    }

    /// <summary>
    /// The entry request of the open menu's row (1C01 for the Sergeant's Arena, 0801 for the Marshal's Melee and the Clerk's Mock Battle);
    /// any other request keeps its native refusal.
    /// </summary>
    private static bool TryDescribe(GameSessionContext session, WorldSnapshot world, IGameRepository repository, PvpKind kind, int sequence, byte mode,
        int target, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        // testing.scenarioPvpEntries: the row opens after the First Battle of this character (Game.Scenario.ScenarioPvpEntries).
        if (Scenario.ScenarioPvpEntries.Rule != Configuration.ScenarioPvpEntriesTestingRule.Closed) { if (Scenario.ScenarioPvpEntries.Closes(kind.Task, repository, session)) return false; } else
        if (Scenario.ScenarioClosedEntries.Closes(kind.Task)) return false;
        if (session.PendingSceneKey != 0 || !CityNpcMenus.TryGetOpen(session, out var menu) ||
            !ReferenceEquals(menu.World, world) || menu.Account != session.AccountId ||
            menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            menu.EntityId != target || !menu.Rows.Contains(kind.Task))
            return false;
        var spawn = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
        Entries.AddOrUpdate(session, new Entry(world, session.AccountId, session.CharacterId, session.CurrentSceneKey,
            target, mode, spawn, kind));
        if (kind.IsArena)
        {
            var cities = CampaignEntryWireCodec.EncodeCities(CampaignEntry.World);
            // testing.scenarioPvpWorld: the map of a scenario 10 character names the Forces 5 / 7 / 9 (Game.Scenario.ScenarioPvpWorld).
            if (Scenario.ScenarioPvpWorld.Active) cities = CampaignEntryWireCodec.EncodeCities(Scenario.ScenarioPvpWorld.World);
            if (ArenaMapsWide) result = GameProtocolResult.One(ArenaWireCodec.BuildEntry(sequence, cities, true, ArenaMapsPreviewTimes())); else
            result = GameProtocolResult.One(ArenaWireCodec.BuildEntry(sequence, cities, true, ArenaWireCodec.PreviewTimes()));
        }
        else
        {
            if (Scenario.ScenarioPvpWorld.Active) result = GameProtocolResult.One(ConfrontWireCodec.BuildEntry(sequence, Scenario.ScenarioPvpWorld.World, kind)); else
            result = GameProtocolResult.One(ConfrontWireCodec.BuildEntry(sequence, CampaignEntry.World, kind));
        }
        if (ArenaWireCodec.ArenaTimeRule != Configuration.ArenaTimeTestingRule.Retail) ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} row of 0x{target:X8} (mode {mode}): entry described, maps " +
            $"[{string.Join(", ", kind.Maps)}], {kind.RoomSeconds / 60} min, Musou tier (rank is not kept by this server; " +
            "no rank rule is applied)."); else
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} row of 0x{target:X8} (mode {mode}): entry described, maps " +
            $"[{string.Join(", ", kind.Maps)}], {kind.TimeLimitSeconds / 60} min, Musou tier (rank is not kept by this server; " +
            "no rank rule is applied).");
        if (MeleeMaps.Wide && !kind.IsArena) MeleeMaps.Log(session.ConnectionId, kind, "0801");
        if (kind.IsArena && ArenaMapsWide) ArenaMapsLog(session, "entry");
        return true;
    }

    private static bool Battlefields(GameSessionContext session, WorldSnapshot world, IGameRepository repository,
        PvpKind kind, int sequence, byte mode, int target, out GameProtocolResult result)
    {
        var request = kind.IsArena ? ArenaWireCodec.BattlefieldRequest : ConfrontWireCodec.BattlefieldRequest;
        // testing.roomCommands retail: Back from the Marshal's room list asks again; a Quick Melee entry never did; off: only the first
        // request.
        if (!TryCurrent(session, world, mode, target, out var entry, kind, BattlefieldPhases(kind)) || entry.Quick)
        {
            result = Refuse(session, request, sequence, $"no {kind.Name} entry");
            return true;
        }
        var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        entry.Force = force;
        entry.Phase = Phase.Listed;
        if (kind == PvpKind.Melee)
        {
            if (Scenario.ScenarioPvpWorld.Active) entry.Offered = ConfrontWireCodec.MeleeRows(Scenario.ScenarioPvpWorld.World, force); else
            entry.Offered = ConfrontWireCodec.MeleeRows(CampaignEntry.World, force);
            if (entry.Offered.Count == 0)
            {
                result = Refuse(session, request, sequence, $"no other Force than {force} in the world");
                return true;
            }
            var counts = OfferedCounts(entry.Offered, force);
            var rows = entry.Offered.Select((offer, index) =>
            {
                var visible = counts[index];
                if (Scenario.ScenarioPvpWorld.Active) return ConfrontWireCodec.Row(kind, offer.Battlefield, offer.Enemy, visible.Rooms, visible.Players, force, Scenario.ScenarioPvpWorld.World); else
                return ConfrontWireCodec.Row(kind, offer.Battlefield, offer.Enemy, visible.Rooms, visible.Players, force, CampaignEntry.World);
            }).ToArray();
            result = GameProtocolResult.One(ConfrontWireCodec.BuildBattlefields(sequence, rows));
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} battlefields (0x{request:X4}) for Force {force}: " +
                string.Join(", ", entry.Offered.Select(offer => $"battlefield {offer.Battlefield} against Force {offer.Enemy}")) +
                $"; maps [{string.Join(", ", kind.Maps)}].");
            if (MeleeMaps.Wide) MeleeMaps.Log(session.ConnectionId, kind, "1201");
            return true;
        }
        if (OpposingArena(kind)) return ArenaOpposingBattlefields(session, kind, entry, force, sequence, request, out result);
        var (rooms, players) = ArenaRoomRegistry.Counts(kind.RoomMode);
        var roomCount = (ushort)Math.Min(rooms, ushort.MaxValue);
        var playerCount = (ushort)Math.Min(players, ushort.MaxValue);
        if (kind.IsArena && ArenaMapsWide) result = GameProtocolResult.One(ArenaWireCodec.BuildBattlefields(sequence, [ArenaMapsRow(force, roomCount, playerCount)])); else
        result = GameProtocolResult.One(ArenaWireCodec.BuildBattlefields(sequence, [ArenaWireCodec.ArenaRow(force, roomCount, playerCount)]));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} battlefields (0x{request:X4}): one row (0x{kind.Row:X2}, " +
            $"Force {force}, maps [{string.Join(", ", kind.Maps)}]; {rooms} room(s), {players} player(s)).");
        if (kind.IsArena && ArenaMapsWide) ArenaMapsLog(session, "battlefields");
        return true;
    }

    /// <summary>1B01 of a Mock Battle entry (sequence only): the map list the task copies before its 0807.</summary>
    private static bool TryMockMaps(GameSessionContext session, WorldSnapshot world, IGameRepository repository, int sequence,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Entries.TryGetValue(session, out var entry) || entry.Kind != PvpKind.Mock || !ReferenceEquals(entry.World, world) ||
            entry.Account != session.AccountId || entry.Character != session.CharacterId || entry.Phase != Phase.Described ||
            session.PendingSceneKey != 0)
            return false;
        entry.Phase = Phase.Listed;
        entry.Force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        result = GameProtocolResult.One(ConfrontWireCodec.BuildMockMaps(sequence, entry.Kind));
        if (MeleeMaps.Wide) MeleeMaps.Log(session.ConnectionId, entry.Kind, "1B01"); else
        ConsoleLog.Info($"Game[{session.ConnectionId}] Mock Confront 1B01: maps [{string.Join(", ", entry.Kind.Maps)}].");
        return true;
    }

    private static bool RoomIds(GameSessionContext session, WorldSnapshot world, PvpKind kind, int sequence, byte mode,
        int target, byte zero, ushort battlefield, byte listMode, out GameProtocolResult result)
    {
        if (!TryCurrent(session, world, mode, target, out var entry, kind, Phase.Listed, Phase.Selected, Phase.Created) ||
            zero != 0 || listMode != kind.ListMode ||
            (kind == PvpKind.Melee ? entry.Offered.All(offer => offer.Battlefield != battlefield) : battlefield != kind.Row))
        {
            result = Refuse(session, ArenaWireCodec.RoomIdsRequest, sequence,
                $"selection {zero}/0x{battlefield:X2}/mode {listMode} outside the {kind.Name} entry");
            return true;
        }
        entry.Phase = Phase.Selected;
        if (OpposingArena(kind)) return ArenaOpposingRoomIds(session, kind, entry.Force, sequence, battlefield, listMode, out result);
        var force = entry.Force;
        var ids = kind == PvpKind.Melee ? ArenaRoomRegistry.OpenRoomIds(room => MeleeVisible(room, (byte)battlefield, force)) :
            kind == PvpKind.Mock && !UniversalMockBattles ? ArenaRoomRegistry.OpenRoomIds(room => room.Mode == kind.RoomMode && room.OwnForce == force) :
            ArenaRoomRegistry.OpenRoomIds(kind.RoomMode);
        result = GameProtocolResult.One(ArenaWireCodec.BuildRoomIds(sequence, ids));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0807 (row 0x{battlefield:X2}, mode {listMode}): " +
            $"{ids.Count} open room(s) [{string.Join(", ", ids.Select(id => $"0x{id:X8}"))}].");
        return true;
    }

    /// <summary>0809: sequence, u8 count (at most 19), count room ids; no task envelope.</summary>
    private static bool TryPage(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, int sequence, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 7 || !Entries.TryGetValue(session, out var entry) || !ReferenceEquals(entry.World, world) ||
            entry.Account != session.AccountId || entry.Character != session.CharacterId || entry.Phase != Phase.Selected)
            return StrayPage(session, packet, sequence, out result);
        var count = packet[6];
        if (count > ArenaWireCodec.MaximumRoomPage || packet.Length != 7 + count * 4)
        {
            result = Refuse(session, ArenaWireCodec.RoomPageRequest, sequence, $"page of {count} ids in {packet.Length} bytes");
            return true;
        }
        var descriptors = DescribePage(session, packet, count, entry.Kind, repository);
        result = GameProtocolResult.One(ArenaWireCodec.BuildRoomPage(sequence, descriptors));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {entry.Kind.Name} 0809: {descriptors.Count} of {count} room(s) described.");
        return true;
    }

    private static bool Probe(GameSessionContext session, WorldSnapshot world, PvpKind kind, int sequence, byte mode, int target,
        int roomId, byte tier, out GameProtocolResult result)
    {
        if (!TryCurrent(session, world, mode, target, out _, kind, Phase.Selected) || tier > ArenaWireCodec.MusouTier ||
            roomId != 0 && !ArenaRoomRegistry.TryGet(roomId, out _))
        {
            result = GameProtocolResult.One(ArenaWireCodec.BuildTierProbe(sequence, CityNpcMenus.BattleUnavailable));
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 080E room 0x{roomId:X8} tier {tier}: refused (0xFFFF1079).");
            return true;
        }
        result = GameProtocolResult.One(ArenaWireCodec.BuildTierProbe(sequence, 0));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 080E room 0x{roomId:X8} tier {tier}: eligible (no tier rule is kept).");
        return true;
    }

    /// <summary>The kind's map when its Confront layout has the eight player objects (prototypes 230..233, 243..246).</summary>
    public static bool HasPlayerLayout(byte map)
    {
        var layouts = CampaignRoomProtocol.Layouts;
        for (var index = 0; index < ArenaBattleCodec.RoleCount; index++)
            if (!layouts.TryGetParticipant(map, PvpKind.Variant, index % 2, index / 2, out _))
                return false;
        return true;
    }

    /// <summary>The Forces of a 0803 as World Selection Forces.</summary>
    private static ArenaWireCodec.CreateSettings WorldForces(ArenaWireCodec.CreateSettings settings, byte force, PvpKind kind)
    {
        var camp = CityForceRecords.CampOf(force);
        if (camp == 0 || camp == force)
            return settings;
        return settings with
        {
            OwnForce = settings.OwnForce == camp ? force : settings.OwnForce,
            EnemyForce = kind == PvpKind.Mock && settings.EnemyForce == camp ? force : settings.EnemyForce,
        };
    }

    private static bool Create(GameSessionContext session, WorldSnapshot world, PvpKind kind, ReadOnlySpan<byte> packet,
        int sequence, byte mode, int target, out GameProtocolResult result)
    {
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var configuration = packet[15..];
        if (!TryCurrent(session, world, mode, target, out var entry, kind, Phase.Selected) ||
            length != configuration.Length || !ArenaWireCodec.TryReadSettings(configuration, out var settings))
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, $"configuration of {configuration.Length} bytes");
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0803 settings: mode 0x{settings.Mode:X2}, Forces " +
            $"{settings.OwnForce}/{settings.EnemyForce}, map {settings.Map}, tier {settings.Tier}, row 0x{settings.Battlefield:X2}, " +
            $"victory condition {settings.VictoryCondition}; bytes {Convert.ToHexString(configuration)}.");
        if (TierRefusal(settings) is { } tierRefusal)
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, tierRefusal);
            return true;
        }
        if (kind == PvpKind.Mock && MockForcesRefusal(settings, entry.Force) is { } mockRefusal)
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, mockRefusal);
            return true;
        }
        if (WorldForces(settings, entry.Force, kind) is var forces && forces != settings)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0803: camp Forces {settings.OwnForce}/{settings.EnemyForce} " +
                $"read as the World Forces {forces.OwnForce}/{forces.EnemyForce}.");
            settings = forces;
        }
        if (OpposingArena(kind) && ArenaOpposingCreateRefusal(settings, entry) is { } arenaRefusal)
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, arenaRefusal);
            return true;
        }
        var offered = entry.Offered.FirstOrDefault(offer => offer.Battlefield == settings.Battlefield);
        if (kind == PvpKind.Melee && (offered.Battlefield == 0 && offered.Enemy == 0 || settings.EnemyForce != offered.Enemy ||
            settings.OwnForce != entry.Force))
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence,
                $"Forces {settings.OwnForce}/{settings.EnemyForce} on battlefield {settings.Battlefield} were not offered to Force {entry.Force}");
            return true;
        }
        if (Scenario.ScenarioPvpWorld.Active && (kind == PvpKind.Melee || OpposingArena(kind)) && ScenarioPvpWorldCampRefusal(settings.OwnForce, settings.EnemyForce) is { } campRefusal)
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, campRefusal);
            return true;
        }
        if (MeleeMaps.RandomPick(kind, settings.Mode, configuration) is { } randomMap) { configuration = MeleeMaps.RandomRequest(session.ConnectionId, kind, configuration, randomMap); settings = settings with { Map = randomMap }; }
        if (ArenaMapsWide && ArenaMapsAdmit(kind, settings)) { } else
        if (MeleeMaps.Wide && MeleeMaps.Admits(kind, settings.Mode, settings.Map)) { } else
        if (settings.Mode != kind.RoomMode || !kind.Maps.Contains(settings.Map))
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence,
                $"not a {kind.Name} configuration (mode {settings.Mode}, map {settings.Map})");
            return true;
        }
        if (!HasPlayerLayout(settings.Map))
        {
            result = Refuse(session, ArenaWireCodec.CreateRequest, sequence, $"map {settings.Map} has no Confront player layout loaded");
            return true;
        }
        if (MeleeObjectives.Active && MeleeObjectives.Keeps(kind.RoomMode, settings.VictoryCondition) && !MeleeMaps.ConfrontOnly(kind.RoomMode, settings.Map))
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0803: melee type {settings.VictoryCondition} " +
                $"({MeleeObjectives.NameOf(settings.VictoryCondition)}) is kept, Judgment {configuration[ArenaWireCodec.JudgmentOffset]} as " +
                $"{MeleeObjectives.JudgmentName(MeleeObjectives.JudgmentFor(configuration[ArenaWireCodec.JudgmentOffset]))}."); else
        if (settings.VictoryCondition != PvpKind.Variant)
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0803: melee type {settings.VictoryCondition} is played as Confront.");
        // Keep the native create-request validation above.
        if (kind == PvpKind.Mock && UniversalMockBattles)
        {
            settings = AssignRandomMockForces(settings);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Universal Mock: room armies {settings.OwnForce}/{settings.EnemyForce} (host Force {entry.Force}).");
        }
        var room = ArenaRoomRegistry.Create(session, world,
            ArenaWireCodec.WithForces(ArenaWireCodec.BuildConfiguration(configuration, kind.RoomMode, settings.Map, kind.TimeLimitSeconds),
                settings.OwnForce, settings.EnemyForce), settings, entry.Scene,
            entry.Spawn);
        entry.Phase = Phase.Created;
        entry.Room = room.Id;
        result = GameProtocolResult.One(ArenaWireCodec.BuildCreate(sequence, room.Id));
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0803: room 0x{room.Id:X8} created on map {settings.Map}, team 0 slot 0.");
        return true;
    }

    /// <summary>0805: envelope, u32 room id, u8 0.</summary>
    private static bool Join(GameSessionContext session, WorldSnapshot world, IGameRepository repository, PvpKind kind,
        int sequence, byte mode, int target, int roomId, byte zero, out GameProtocolResult result)
    {
        var chosenSide = MockSideOf(kind, ref zero);
        if (!TryCurrent(session, world, mode, target, out var entry, kind, Phase.Selected, Phase.Created) || zero != 0 ||
            !world.TryGetScene(RoomSceneKey, out var scene) || scene.Kind != SceneKind.QuestRoom)
        {
            result = Refuse(session, ArenaWireCodec.JoinRequest, sequence, $"room 0x{roomId:X8} outside the {kind.Name} entry");
            return true;
        }
        if (ArenaRoomRegistry.TryGet(roomId, out var wanted) && wanted.Mode != kind.RoomMode)
        {
            result = Refuse(session, ArenaWireCodec.JoinRequest, sequence, $"room 0x{roomId:X8} is of another kind");
            return true;
        }
        int? team = null;
        if (kind == PvpKind.Melee && ArenaRoomRegistry.TryGet(roomId, out var meleeRoom) &&
            !(meleeRoom.Members().Any(item => item.ConnectionId == session.ConnectionId)))
        {
            var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
            team = force == meleeRoom.OwnForce ? 0 : force == meleeRoom.EnemyForce ? 1 : -1;
            if (team < 0)
            {
                result = Refuse(session, ArenaWireCodec.JoinRequest, sequence,
                    $"room 0x{roomId:X8} is Force {meleeRoom.OwnForce} against {meleeRoom.EnemyForce}; Force {force} has no side in it");
                return true;
            }
        }
        if (OpposingArena(kind) && !ArenaOpposingTeam(session, repository, roomId, ref team, out var arenaRefusal))
        {
            result = Refuse(session, ArenaWireCodec.JoinRequest, sequence, arenaRefusal);
            return true;
        }
        if (chosenSide is not null) team = chosenSide;
        if (!ArenaRoomRegistry.TryJoin(session, roomId, entry.Scene, entry.Spawn, team, out var room, out var member, out var refusal))
        {
            if (MockSideFull(chosenSide, refusal)) result = RefuseMockSide(session, sequence, roomId, chosenSide); else
            result = Refuse(session, ArenaWireCodec.JoinRequest, sequence, $"room 0x{roomId:X8}: {refusal}");
            return true;
        }
        Entries.Remove(session);
        CampaignRoomProtocol.Reset(session);
        CampaignCouncilProtocol.Reset(session);
        CampaignCouncilProtocol.Stage(session, scene, scene.Spawn);
        // Separate frames, as the Campaign room's 0805 and its 680B.
        result = new GameProtocolResult([
            GameOutboundFrame.One(ArenaWireCodec.BuildJoin(sequence)),
            GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(scene))]);
        if (chosenSide is not null) LogMockSide(session, kind, room, member, chosenSide); else
        ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} 0805 room 0x{room.Id:X8}: team {member.Team} slot {member.Slot}; " +
            "entering the room.");
        if (ArenaRoomRegistry.CancelCountdown(room))
            ConsoleLog.Info($"Game[{session.ConnectionId}] {kind.Name} room 0x{room.Id:X8}: countdown cancelled by a new player.");
        PushRoom(room, session.ConnectionId, ArenaWireCodec.RoomJoined, repository, false);
        return true;
    }

    /// <summary>The Game-sync of the room scene is accepted only for a member of an Arena room.</summary>
    public static bool Admits(GameSessionContext session, int sceneKey) =>
        sceneKey == RoomSceneKey && ArenaRoomRegistry.TryFind(session, out _, out var member) &&
        member.Phase != ArenaRoomRegistry.MemberPhase.Created;

    private static bool TryRoom(GameSessionContext session, ReadOnlySpan<byte> packet, GameOpcode opcode, int sequence,
        IGameRepository repository, ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (member.Phase == ArenaRoomRegistry.MemberPhase.Created)
            return false;
        switch (opcode)
        {
            case GameOpcode.QuestRoomDescriptor when packet.Length == 10:
            case GameOpcode.QuestRoomLoadout when packet.Length == 10:
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var character = repository.GetCharacter(session.AccountId, session.CharacterId);
                if (character is null)
                {
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, -1));
                    return true;
                }
                if (handle != room.Id)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] {KindOf(room).Name} 0x{(ushort)opcode:X4} carries room " +
                        $"0x{handle:X8}, not the room 0x{room.Id:X8}; answered with the member's room.");
                if (opcode == GameOpcode.QuestRoomDescriptor)
                {
                    ArenaRoomRegistry.SetPhase(member, ArenaRoomRegistry.MemberPhase.Described);
                    ArenaRoomRegistry.ArmPreparation(room);
                    var players = ArenaRoomRegistry.Project(room, session.ConnectionId,
                        other => repository.GetCharacter(other.Account, other.Character));
                    result = GameProtocolResult.One(ArenaWireCodec.BuildDescriptor(sequence, room.Id, players,
                        ArenaRoomRegistry.ConfigurationForClient(room)));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] {KindOf(room).Name} room 0x{room.Id:X8} described: mode " +
                        $"{room.Mode}, map {room.Map}, " +
                        (BattleLayoutRandomizer.Enabled ? "layout picked at launch, " : $"variant {PvpKind.Variant}, ") +
                        $"{players.Count} player(s) [" +
                        string.Join(", ", players.Select(player => $"team {player.Team} slot {player.Slot} {player.Character.Name}" +
                            (player.Recipient ? " (self)" : ""))) + "].");
                }
                else
                {
                    result = GameProtocolResult.One(TeamLoadout(session, sequence, repository, room, member, character));
                }
                return true;
            }
            case GameOpcode.QuestRoomReady when packet.Length == 11:
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var selector = packet[10];
                if (handle != room.Id || selector > 1)
                {
                    result = GameProtocolResult.One(ArenaWireCodec.BuildReady(sequence, room.Id, -1,
                        ArenaRoomRegistry.PreparationTimer(room), false, TeamReady(room, member.Team)));
                    return true;
                }
                if (room.Phase == ArenaRoomRegistry.RoomPhase.Launched)
                {
                    result = GameProtocolResult.One(ArenaWireCodec.BuildReady(sequence, room.Id, 0,
                        ArenaWireCodec.CountdownTimer, false, TeamReady(room, member.Team)));
                    return true;
                }
                ArenaRoomRegistry.SetReady(member, selector == 0, room);
                var cancelled = selector == 1 && ArenaRoomRegistry.CancelCountdown(room);
                long generation = 0;
                var countdown = selector == 0 && ArenaRoomRegistry.TryBeginCountdown(room, out generation);
                var timer = countdown || room is { Phase: ArenaRoomRegistry.RoomPhase.Countdown, ForcedPreparationStart: true }
                    ? ArenaWireCodec.CountdownTimer : ArenaRoomRegistry.PreparationTimer(room);
                result = GameProtocolResult.One(ArenaWireCodec.BuildReady(sequence, room.Id, 0, timer, countdown,
                    TeamReady(room, member.Team)));
                PushReady(room, session.ConnectionId, timer, countdown);
                result = WithReadyCheck(result, session.ConnectionId, room, member.Team);
                var players = ArenaRoomRegistry.Members(room);
                ConsoleLog.Info($"Game[{session.ConnectionId}] Arena room 0x{room.Id:X8} team {member.Team} slot {member.Slot}: " +
                    (selector == 0 ? "ready" : "not ready") + $"; {players.Count(item => item.Ready)} of {players.Count} ready " +
                    $"(team 0: {players.Count(item => item.Team == 0)}, team 1: {players.Count(item => item.Team == 1)})" +
                    (countdown ? $"; {(room.ForcedPreparationStart ? "preparation time expired" : "all ready")}, launch in {FirstBattleWireCodec.LaunchDelaySeconds} s." :
                        cancelled ? "; countdown cancelled." : "."));
                if (countdown)
                    ScheduleLaunch(room, generation, repository);
                return true;
            }
            case GameOpcode.QuestRoomLeave when packet.Length == 16:
            {
                var handle = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var accepted = handle == room.Id && room.Phase != ArenaRoomRegistry.RoomPhase.Launched;
                result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, accepted ? 0 : -1));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Arena room 0x{handle:X8} leave (client character field " +
                    $"{BinaryPrimitives.ReadInt32BigEndian(packet[10..])}, reason {packet[15]}): {(accepted ? "accepted" : "refused")}.");
                return true;
            }
            case GameOpcode.QuestRoomClose when packet.Length == 7:
            {
                if (room.Phase == ArenaRoomRegistry.RoomPhase.Launched ||
                    !room.World.TryGetScene(member.SourceScene, out var town))
                {
                    result = GameProtocolResult.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence, -1));
                    return true;
                }
                ArenaRoomRegistry.Leave(session, out _);
                // testing.roomCommands retail: removed by its leader at this same moment, this 080D is the way back; off.
                if (RoomCommands.On) ArenaRoomRegistry.ForgetRemoval(session);
                PushRoom(room, session.ConnectionId, ArenaWireCodec.RoomLeft, repository, false);
                CampaignCouncilProtocol.Stage(session, town, member.SourceSpawn);
                result = new GameProtocolResult([
                    GameOutboundFrame.One(CampaignRoomWireCodec.BuildAcknowledgement(opcode, sequence)),
                    GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(town))]);
                ConsoleLog.Info($"Game[{session.ConnectionId}] Arena room 0x{room.Id:X8} left; back to town 0x{town.Key:X8}.");
                return true;
            }
            default:
                return TryPreparation(session, packet, opcode, sequence, repository, room, member, out result);
        }
    }

    /// <summary>6D03 (the room as each of them sees it) and the 6D04 of both teams to every other player in the room scene.</summary>
    private static void PushRoom(ArenaRoomRegistry.Room room, long except, byte kind, IGameRepository repository, bool countdown,
        RemovedPlayer? removed = null)
    {
        if (TrySerializedRoom(room, except, kind, repository, countdown, removed)) return;
        repository = PeerRecords.Reader(repository);
        foreach (var other in ArenaRoomRegistry.Members(room))
        {
            if (other.ConnectionId == except || other.Phase != ArenaRoomRegistry.MemberPhase.Described) continue;
            var players = ArenaRoomRegistry.Project(room, other.ConnectionId,
                item => repository.GetCharacter(item.Account, item.Character));
            var packets = new List<byte[]> { BuildRoomPart(room.Id, kind, other.ConnectionId, removed,
                ArenaWireCodec.BuildDescriptorBlob(room.Id, players, ArenaRoomRegistry.ConfigurationForClient(room))) };
            packets.AddRange(ReadyPushes(room, countdown ? ArenaWireCodec.CountdownTimer : ArenaRoomRegistry.PreparationTimer(room), countdown));
            ScenePresence.TryPush(other.ConnectionId, packets, null);
        }
        ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} {(kind == ArenaWireCodec.RoomJoined ? "gained" : "lost")} a player; " +
            $"{ArenaRoomRegistry.Members(room).Count} player(s) in it.");
    }

    private static void PushReady(ArenaRoomRegistry.Room room, long except, int timer, bool countdown)
    {
        if (TrySerializedReady(room, except, countdown)) return;
        foreach (var other in ArenaRoomRegistry.Members(room))
            if (other.Phase == ArenaRoomRegistry.MemberPhase.Described)
                ScenePresence.TryPush(other.ConnectionId, ReadyPushes(room, timer, countdown && other.ConnectionId != except), null);
    }

    /// <summary>6D04 for team 0 and team 1; only the first carries the countdown message.</summary>
    private static List<byte[]> ReadyPushes(ArenaRoomRegistry.Room room, int timer, bool countdown) =>
    [
        ArenaWireCodec.BuildReadyPush(room.Id, timer, countdown, 0, TeamReady(room, 0)),
        ArenaWireCodec.BuildReadyPush(room.Id, timer, false, 1, TeamReady(room, 1)),
    ];

    private static void ScheduleLaunch(ArenaRoomRegistry.Room room, long generation, IGameRepository repository)
    {
        if (Battle.Split.GameSplit.Current is { } split && ScheduleOnLaunchThreads(split, room, generation, repository)) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(FirstBattleWireCodec.LaunchDelaySeconds));
            LaunchOrReopen(room, generation, repository);
        });
    }

    /// <summary>The end of the countdown.</summary>
    internal static ArenaMatch? Launch(ArenaRoomRegistry.Room room, long generation, IGameRepository repository)
    {
        if (!ArenaRoomRegistry.TryLaunch(room, generation, out var members))
        {
            ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} launch {generation} is no longer current.");
            AfterStaleLaunch(room);
            return null;
        }
        var kind = KindOf(room);
        var layouts = CampaignRoomProtocol.Layouts;
        var variant = BattleLayoutRandomizer.Select(layouts, kind, room.Map, room.Id, StrongholdArenaField(kind, room.Map));
        var objects = new List<CampaignMeleeObject>(ArenaBattleCodec.RoleCount);
        for (var index = 0; index < ArenaBattleCodec.RoleCount; index++)
            if (layouts.TryGetParticipant(room.Map, variant, index % 2, index / 2, out var item))
                objects.Add(item);
        if (_handoffs is not { } handoffs || _presentation is not { } presentation || objects.Count != ArenaBattleCodec.RoleCount)
        {
            ConsoleLog.Warning($"Game: {kind.Name} room 0x{room.Id:X8} cannot launch: " +
                (objects.Count != ArenaBattleCodec.RoleCount ? $"the map {room.Map} layout is not loaded." : "no Battle handoff is configured."));
            ArenaRoomRegistry.Reopen(room);
            PushReady(room, 0, ArenaRoomRegistry.PreparationTimer(room), false);
            return null;
        }
        var participants = new List<ArenaParticipant>();
        var loadoutNotes = new List<string>();
        var launchStarted = Environment.TickCount64;
        if (Battle.Split.GameSplit.Current is { } split) split.Settle.Settle(repository as IBattleResultGateway, members.Select(item => item.Character).ToArray(), TimeSpan.FromSeconds(2)); else
        (repository as IBattleResultGateway)?.Settle(members.Select(item => item.Character).ToArray(), TimeSpan.FromSeconds(2));
        foreach (var team in new[] { 0, 1 })
        {
            var ordered = members.Where(item => item.Team == team).OrderBy(item => ArenaRoomRegistry.RowOf(members, item)).ToArray();
            for (var slot = 0; slot < ordered.Length; slot++)
            {
                var member = ordered[slot];
                var character = repository.GetCharacter(member.Account, member.Character);
                if (character is null) continue;
                var index = slot * 2 + team;
                var loadout = WithGear(WithTemper(FreezeSeat(room, member, character, index, loadoutNotes, repository), character));
                if (WeaponEmblems.On || ArenaMatch.WeaponElementOn) loadout = WeaponBattleCopy.Freeze(loadout);
                if (GearCrafts.InBattle) loadout = GearCrafts.WithResist(loadout, repository);
                if (WeaponBasicStats.InBattle) loadout = WeaponBasicStats.WithBasic(loadout);
                if (BattleGearColours.InBattle) loadout = BattleGearColours.WithColours(loadout);
                participants.Add(new ArenaParticipant(index, member.Account, member.Character, character.Name, character.Force,
                    loadout?.Weapon.CatalogId ?? character.WeaponId, objects[index], member.SourceScene, member.SourceSpawn,
                    member.ConnectionId) { Loadout = loadout });
            }
        }
        var bases = kind.IsArena || !layouts.TryGetBases(room.Map, variant, out var found) ? [] : found;
        if (StrongholdArenaField(kind, room.Map) && layouts.TryGetBases(room.Map, variant, out var strongholdBases)) bases = strongholdBases;
        var authoredBases = bases;
        bases = BattleBaseElements.ForBattle(bases);
        bases = BattleBaseElements.DrawElements(authoredBases, bases);
        var rules = new ArenaRules(kind.Name, kind.BattleMode, room.Map, variant, kind.TimeLimitSeconds, bases)
        {
            Sources = kind.BattleMode == ArenaBattleCodec.ArenaMode
                ? CampaignNpcPlanner.PlanArena(layouts, room.Map, variant, bases)
                : ArenaBattleCodec.WithOfficerGuards(CampaignNpcPlanner.Plan(layouts, room.Map, variant, bases)),
            SceneObjects = BattleSceneObjects.Of(room.Map, variant),
            Battlefield = room.Battlefield,
            RetreatPowerup = room.Configuration[ArenaWireCodec.RetreatPowerupOffset],
            Layouts = layouts,
        };
        if (MeleeObjectives.Active && !kind.IsArena) rules = MeleeObjectives.LaunchRules(room.Id, room.Configuration, rules);
        if (LobbyJudgment.Active && !kind.IsArena) rules = LobbyJudgment.LaunchRules(room.Id, room.Configuration, rules);
        if (StrongholdArenaField(kind, room.Map)) rules = rules with { Sources = ArenaBattleCodec.WithOfficerGuards(rules.Sources) };
        if (RoomStartAnyTeam || (kind == PvpKind.Mock && UniversalMockBattles)) rules = RoomStartRules(room, participants, rules);
        if (MeleeMaps.Wide && !kind.IsArena) rules = rules with { TimeLimitSeconds = MeleeMaps.TimeFor(kind, room.Map) };
        if (ArenaWireCodec.ArenaTimeRule != Configuration.ArenaTimeTestingRule.Retail && kind.IsArena) rules = rules with { TimeLimitSeconds = kind.RoomSeconds };
        var prepared = new PreparedLaunch(room, generation, members, kind, objects, participants, loadoutNotes, rules, handoffs,
            presentation, launchStarted);
        if (Battle.Split.GameSplit.Current is { } remote && TryLaunchRemote(remote, prepared))
            return null;
        return Commit(prepared);
    }

    /// <summary>
    /// The launch in this process (on battle.port): the shared ArenaMatch, the launch entry, every member's Battle lease, the registration,
    /// then 6C01/6D01 to each Game connection.
    /// </summary>
    private static ArenaMatch? Commit(PreparedLaunch prepared)
    {
        var (room, generation, members, kind, objects, participants, loadoutNotes, rules, handoffs, presentation, _) = prepared;
        var match = new ArenaMatch(room.Id, generation, room.Settings.Tier, participants, objects, ArenaBattleProtocol.LifeOf,
            rules: rules);
        Launched[(room.Id, generation)] = members.Select(item => (item.ConnectionId, item.Account, item.Character)).ToArray();
        var armed = new List<BattleAdmission>();
        foreach (var member in members)
        {
            var admission = new BattleAdmission(member.Account, member.Character, room.Id, member.ConnectionId, generation);
            if (!handoffs.TryArm(admission, member.Session.LoginToken, member.Session.RemoteAddress,
                    TimeSpan.FromSeconds(FirstBattleWireCodec.HandoffLifetimeSeconds)))
            {
                foreach (var done in armed) handoffs.TryRevoke(done.CharacterId, generation);
                Launched.TryRemove((room.Id, generation), out _);
                ArenaRoomRegistry.Reopen(room);
                PushReady(room, 0, ArenaRoomRegistry.PreparationTimer(room), false);
                ConsoleLog.Warning($"Game: Arena room 0x{room.Id:X8} launch refused: the Battle handoff of character " +
                    $"{member.Character} could not be armed (a pending battle?). The room waits again.");
                return null;
            }
            armed.Add(admission);
        }
        ArenaBattleRegistry.Register(match);
        LogLoadouts(room, participants, loadoutNotes);
        if (WeaponEmblems.On || ArenaMatch.WeaponElementOn) ConsoleLog.Info(WeaponBattleCopy.LaunchLine(room.Id, participants));
        foreach (var member in members)
            ScenePresence.TryPush(member.ConnectionId,
                [FirstBattleLobbyCodec.BuildEndpoint(presentation), FirstBattleLobbyCodec.BuildStart()], null);
        ConsoleLog.Info($"Game: {kind.Name} room 0x{room.Id:X8} launched as match {match.Id} (generation {generation}, " +
            $"battle mode {rules.Mode}, map {rules.Map}, {rules.Bases.Count} bases, {rules.Sources.Count} NPC groups, " +
            $"{rules.TimeLimitSeconds / 60} min): " +
            string.Join(", ", participants.Select(item => $"p{item.Index} team {item.Team} {item.Name} object {item.Spawn.ObjectId}")) +
            "; 6C01/6D01 sent.");
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(2));
            ArenaRoomRegistry.Close(room);
            Launched.TryRemove((room.Id, generation), out _);
        });
        return match;
    }

    private static bool[] TeamReady(ArenaRoomRegistry.Room room, int team)
    {
        var ready = new bool[ArenaWireCodec.TeamCapacity];
        var members = ArenaRoomRegistry.Members(room);
        foreach (var member in members)
            if (member.Team == team)
                ready[ArenaRoomRegistry.RowOf(members, member)] = member.Ready;
        return ready;
    }

    private static PvpKind KindOf(ArenaRoomRegistry.Room room) => PvpKind.ForRoomMode(room.Mode) ?? PvpKind.Arena;

    private static bool MeleeVisible(ArenaRoomRegistry.Room room, byte battlefield, byte force) =>
        room.Mode == PvpKind.Melee.RoomMode && room.Battlefield == battlefield && (room.OwnForce == force || room.EnemyForce == force);

    private static bool TryCurrent(GameSessionContext session, WorldSnapshot world, byte mode, int target,
        out Entry entry, PvpKind kind, params Phase[] phases)
    {
        return Entries.TryGetValue(session, out entry!) && entry.Kind == kind && ReferenceEquals(entry.World, world) &&
               entry.Account == session.AccountId && entry.Character == session.CharacterId &&
               entry.Scene == session.CurrentSceneKey && session.PendingSceneKey == 0 &&
               entry.Target == target && entry.Mode == mode && phases.Contains(entry.Phase);
    }

    private static GameProtocolResult Refuse(GameSessionContext session, ushort opcode, int sequence, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Arena 0x{opcode:X4} refused (0xFFFF1079): {reason}.");
        return GameProtocolResult.One(ArenaWireCodec.BuildRefusal(opcode, sequence));
    }

    internal static void Reset(GameSessionContext session) => Entries.Remove(session);
}
