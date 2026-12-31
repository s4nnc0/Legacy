using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;
using System.Text;

namespace Legacy.Server.Game;

public sealed class GameProtocolProcessor
{
    private const int MaximumClientProtocolReportBytes = 8_189;
    private const int MaximumClientProtocolReportLineCharacters = 512;
    private readonly IGameRepository _repository;
    private readonly LoginTicketRegistry _tickets;
    private readonly WorldSnapshot _world;
    private readonly BattleHandoffRegistry _battleHandoffs;
    private readonly BattlePresentation _battlePresentation;
    private readonly GameReturnRegistry _gameReturns;
    private readonly ClientGearCatalog _gearCatalog;
    private readonly ClientWeaponCatalog _weaponCatalog;

    /// <summary>testing.progression retail: the gear catalog the House report's gear lists read (Scenario.RetailWardrobe).</summary>
    internal ClientGearCatalog ReportGearCatalog => _gearCatalog;

    public GameProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        WorldSnapshot world)
        : this(
            repository,
            tickets,
            world,
            new BattleHandoffRegistry(),
            new BattlePresentation(System.Net.IPAddress.Loopback, 9001),
            new GameReturnRegistry(),
            ClientGearCatalog.Empty)
    {
    }

    public GameProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        WorldSnapshot world,
        BattleHandoffRegistry battleHandoffs,
        BattlePresentation battlePresentation)
        : this(
            repository,
            tickets,
            world,
            battleHandoffs,
            battlePresentation,
            new GameReturnRegistry(),
            ClientGearCatalog.Empty)
    {
    }

    public GameProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        WorldSnapshot world,
        BattleHandoffRegistry battleHandoffs,
        BattlePresentation battlePresentation,
        GameReturnRegistry gameReturns)
        : this(
            repository,
            tickets,
            world,
            battleHandoffs,
            battlePresentation,
            gameReturns,
            ClientGearCatalog.Empty)
    {
    }

    public GameProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        WorldSnapshot world,
        BattleHandoffRegistry battleHandoffs,
        BattlePresentation battlePresentation,
        GameReturnRegistry gameReturns,
        ClientGearCatalog gearCatalog)
        : this(
            repository,
            tickets,
            world,
            battleHandoffs,
            battlePresentation,
            gameReturns,
            gearCatalog,
            ClientWeaponCatalog.Empty)
    {
    }

    public GameProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        WorldSnapshot world,
        BattleHandoffRegistry battleHandoffs,
        BattlePresentation battlePresentation,
        GameReturnRegistry gameReturns,
        ClientGearCatalog gearCatalog,
        ClientWeaponCatalog weaponCatalog)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _tickets = tickets ?? throw new ArgumentNullException(nameof(tickets));
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _battleHandoffs = battleHandoffs ?? throw new ArgumentNullException(nameof(battleHandoffs));
        _battlePresentation = battlePresentation ??
            throw new ArgumentNullException(nameof(battlePresentation));
        _gameReturns = gameReturns ?? throw new ArgumentNullException(nameof(gameReturns));
        _gearCatalog = gearCatalog ?? throw new ArgumentNullException(nameof(gearCatalog));
        _weaponCatalog = weaponCatalog ?? throw new ArgumentNullException(nameof(weaponCatalog));
    }

    public GameProtocolResult Process(GameSessionContext session, ReadOnlySpan<byte> packet)
    {
        // FirstBattleReport and GuildTag may re-enter Process for their inner request.
        var outer = !Legacy.Server.Game.Scenario.FirstBattleReport.Inside && !GuildTag.Inside;
        var response = ProcessCore(session, packet);
        if (outer && session.RemountOnSync && packet.Length >= 2 && session.PendingSceneKey == 0 &&
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) is GameOpcode.MovementFull or GameOpcode.MovementShort or GameOpcode.Heartbeat)
        {
            var animal = session.Lieutenants.MountTargetFor(session.CurrentSceneKey);
            if (!session.MountForbidden && animal != 0 && session.Lieutenants.IsActiveInScene(animal, session.CurrentSceneKey))
            {
                session.RemountOnSync = false;
                session.Mounted = true;
                session.Riding.Position = session.LastPosition;
                var attach = GameWireCodec.BuildMount(GameWireCodec.PlayerEntityId, animal,
                    MountSpeed.Rule == Legacy.Server.Configuration.MountSpeedTestingRule.Run ? (ushort)84 : MountSpeed.MountField,
                    session.LastPosition, 1);
                response = new GameProtocolResult([.. response.Frames, GameOutboundFrame.One(attach)]);
                ScenePresence.Remounted(session, GameProtocolResult.One(attach));
                ConsoleLog.Info($"Game[{session.ConnectionId}] post-load remount {animal} in {session.CurrentSceneKey:X8}");
            }
        }
        return outer && GearSets.Enabled
            ? GearSets.WithStatus(session, packet, response, _world, _repository)
            : response;
    }

    private GameProtocolResult ProcessCore(GameSessionContext session, ReadOnlySpan<byte> packet)
    {
        // testing.guildNames retail: the guild's name in every 03:0F of a player, behind everything that changes one (GuildTag); off: none.
        if (GuildTag.On && !GuildTag.Inside) return GuildTag.Around(this, session, packet, _repository);
        if (Legacy.Server.Configuration.ProgressionRules.Retail && !Legacy.Server.Game.Scenario.FirstBattleReport.Inside) return Legacy.Server.Game.Scenario.HydrationWatch.Observe(session, packet, Legacy.Server.Game.Scenario.FirstBattleReport.Around(this, session, packet, _world, _repository, _weaponCatalog), _world); else
        if (Legacy.Server.Configuration.ProgressionRules.Retail && !Legacy.Server.Game.Scenario.FirstBattleReport.Inside) return Legacy.Server.Game.Scenario.FirstBattleReport.Around(this, session, packet, _world, _repository, _weaponCatalog); else
        if (Diagnostics.PacketLog.UnknownBounded) Diagnostics.PacketLog.Enter(session); else
        ArgumentNullException.ThrowIfNull(session);
        // testing.progression retail: the quest engine (Game.Scenario.QuestBoard).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.QuestBoard.TryProcess(session, packet, _world, _repository, out var questBoard)) return questBoard; else
        // testing.progression retail: after quest 574 the Instructor's click starts 5740204 and its reward panel (035D / 035B / 0360)
        // records 574 → 545 on 0360 (Game.Scenario.FlasksReport).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.FlasksReport.TryProcess(session, packet, _world, _repository, out var flasksReport)) return flasksReport; else
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.BasesReport.TryProcess(session, packet, _world, _repository, out var basesReport)) return basesReport; else
        // testing.progression retail: after quest 546's battle the Instructor's click starts 5460202 and its 1114 records 546 Completed
        // (Game.Scenario.ItemsReport).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.ItemsReport.TryProcess(session, packet, _world, _repository, out var itemsReport)) return itemsReport; else
        // testing.progression retail: the Courtyard Instructor's click by the Stage and the quest, the entry script of a quest battle
        // (Game.Scenario.QuestRoomSession).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.QuestRoomSession.TryProcess(session, packet, _world, _repository, out var questRoom)) return questRoom; else
        // testing.progression retail: the Clerk's Execute Quest, C2S 0803 / 0805 into the QUEST room of a city quest
        // (Game.Scenario.CityQuestRoom).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.CityQuestRoom.TryProcess(session, packet, _world, _repository, out var cityRoom)) return cityRoom; else
        // testing.progression retail: Battle Preparations (task 0xB7) in the QUEST room of 573 / 574 / 545 / 546: 0A0B task 7 / 4 / 6 mode
        // 4 and 080C (Game.Scenario.QuestRoomPreparation).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.QuestRoomPreparation.TryProcess(session, packet, _world, _repository, _weaponCatalog, out var questPreparation)) return Legacy.Server.Game.Scenario.RetailProgressPackets.Apply(session, questPreparation, _repository); else
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.SettlementProtocol.TryProcess(session, packet, _repository, out var scenarioSettlement)) return scenarioSettlement; else
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.LocationMarkers.TryProcess(session, packet, _world, out var locationMarker)) return locationMarker; else
        if (NpcServiceProtocol.TryProcess(session, packet, _world, _repository, _weaponCatalog, out var npcService))
            // testing.progression retail: the character's own Officer, Status and title (Game.Scenario.RetailProgressPackets).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) return Legacy.Server.Game.Scenario.RetailProgressPackets.Apply(session, npcService, _repository); else
            if (CharacterStatus.On) return CharacterStatus.Apply(session, npcService); else
            return npcService;
        if (Diagnostics.PacketLog.UnknownBounded && Diagnostics.PacketLog.PanelUnknown(session, packet, _world)) return GameProtocolResult.None; else
        if (MarketPanelPolicy.TrySwallowLast(session, packet, _world, out var swallowed))
            return swallowed;
        // testing.progression retail: C2S 14 08 of command 195 in the character's own House (Game.Scenario.HouseOwnerCommand).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.HouseOwnerCommand.TryAnswer(session, packet, out var houseCommand))
            return houseCommand;
        // testing.progression retail: C2S 03 2F of the Bed's Reincarnate row (Game.Scenario.HouseBedReincarnate).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.HouseBedReincarnate.TryAnswer(session, packet, out var bedReincarnate))
            return bedReincarnate;
        // testing.progression retail: C2S 10 06 of the Desk's Outbox, a sent post selected (Game.Scenario.MailOutboxSelection).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.MailOutboxSelection.TryAnswer(session, packet, out var outboxSelection))
            return outboxSelection;
        // testing.progression retail: C2S 10 07 / 10 12 / 10 13 / 10 14 of the Desk's Inbox (Game.Scenario.MailInboxRequests).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.MailInboxRequests.TryAnswer(session, packet, out var inboxRequest))
            return inboxRequest;
        // testing.progression retail: C2S 04 08 / 04 0A of the Friends tasks 12 / 13, answered on 04 02 / 04 0A
        // (Game.Scenario.FriendsRequests).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.FriendsRequests.TryAnswer(session, packet, out var friendsRequest))
            return friendsRequest;
        var reader = new NetworkPacketReader(packet);
        if (!reader.TryReadUInt16(out var rawOpcode))
            throw new InvalidDataException("Game packet has no opcode.");
        var opcode = (GameOpcode)rawOpcode;
        var response = opcode switch
        {
            GameOpcode.Login => ProcessLogin(session, ref reader),
            GameOpcode.Heartbeat => ProcessHeartbeat(session, ref reader),
            GameOpcode.RoomState => ProcessRoomState(session, ref reader),
            GameOpcode.GameSync => ProcessGameSync(session, ref reader),
            GameOpcode.CompanionPanelShort => ProcessCompanionPacket(session, ref reader, 15),
            GameOpcode.CompanionPanelLong => ProcessCompanionPacket(session, ref reader, 25),
            GameOpcode.CompanionMovement or GameOpcode.CompanionState or GameOpcode.CompanionAction
                => ProcessCompanionMovement(session, opcode, ref reader),
            GameOpcode.CompanionCommand => ProcessCompanionCommand(session, ref reader),
            GameOpcode.CompanionExtra => ProcessHouseDataRequest(session, ref reader),
            GameOpcode.HouseDataRequest => ProcessHouseRosterRequest(session, ref reader),
            GameOpcode.MovementShort => ProcessShortMovement(session, ref reader),
            GameOpcode.MovementFull => ProcessFullMovement(session, ref reader),
            GameOpcode.EntityInfo => ProcessEntityInfo(session, ref reader),
            GameOpcode.EntityPosition => ProcessEntityPosition(session, ref reader),
            GameOpcode.EntityAppearanceVariant11 => ProcessAppearance(
                session, ref reader, GameOpcode.EntityAppearanceVariant11),
            GameOpcode.EntityAppearance => ProcessAppearance(
                session, ref reader, GameOpcode.EntityAppearance),
            GameOpcode.CharacterPanel => ProcessSimpleResult(
                session, ref reader, GameOpcode.CharacterPanel, 0),
            GameOpcode.Friends => ProcessFriends(session, ref reader),
            GameOpcode.ChatSend => ProcessChat(session, ref reader),
            GameOpcode.TutorialBattleAccept => ProcessTutorialBattleAccept(session, ref reader),
            GameOpcode.TutorialBattleFinalize => ProcessTutorialBattleFinalize(session, ref reader),
            GameOpcode.LieutenantAcknowledge => ProcessLieutenantAcknowledge(session, ref reader),
            GameOpcode.TitleListData => ProcessTitleListData(session, ref reader),
            GameOpcode.WarRecordsData => ProcessWarRecordsData(session, ref reader),
            GameOpcode.QuestHistoryData or GameOpcode.DomesticContributionData or
                GameOpcode.ChroniclesRecordData =>
                ProcessWarRecordsPage(session, opcode, ref reader),
            GameOpcode.QuestRoomDescriptor or GameOpcode.QuestRoomLoadout or
                GameOpcode.QuestRoomReady or GameOpcode.QuestRoomLeave or GameOpcode.QuestRoomClose
                => ProcessQuestRoom(session, opcode, ref reader),
            GameOpcode.HouseFurnitureCancel => ProcessHouseFurnitureCancel(session, ref reader),
            GameOpcode.HouseFurnitureSelect => ProcessHouseFurnitureSelect(session, ref reader),
            GameOpcode.HouseFurnitureData => ProcessHouseFurnitureData(session, ref reader),
            GameOpcode.HouseFurnitureBootstrap => ProcessHouseFurnitureBootstrap(session, ref reader),
            GameOpcode.GardenShedOpen => ProcessGardenShedOpen(session, ref reader),
            GameOpcode.GardenShedInitialize => ProcessGardenShedInitialize(session, ref reader),
            GameOpcode.GardenShedCancel => ProcessGardenShedCancel(session, ref reader),
            GameOpcode.DataTransferStart => ProcessFurnitureTransferStart(session, ref reader),
            GameOpcode.DataTransferChunk => ProcessFurnitureTransferChunk(session, ref reader),
            GameOpcode.SceneTaskAction => ProcessSceneTaskAction(session, ref reader),
            GameOpcode.SceneTaskData => ProcessSceneTaskData(session, ref reader),
            GameOpcode.MailInbox => ProcessMailInbox(session, rawOpcode, ref reader),
            GameOpcode.MailOutbox => ProcessMailOutbox(session, rawOpcode, ref reader),
            GameOpcode.MailBody => ProcessMailBody(session, rawOpcode, ref reader),
            GameOpcode.MailSentBody => ProcessMailSentBody(session, rawOpcode, ref reader),
            GameOpcode.MailDiscard => ProcessMailDiscard(session, rawOpcode, ref reader),
            GameOpcode.MailSend => ProcessMailSend(session, rawOpcode, ref reader),
            GameOpcode.MailCompose => ProcessMailCompose(session, rawOpcode, ref reader),
            GameOpcode.MailPanelRequest => ProcessMailPanelRequest(session, rawOpcode, ref reader),
            GameOpcode.SceneObjectInteraction => ProcessSceneObjectInteraction(session, ref reader),
            GameOpcode.NpcInteraction => ProcessNpcInteraction(session, ref reader),
            GameOpcode.SceneInteraction => ProcessSceneInteraction(session, ref reader),
            GameOpcode.InitData => ProcessSimpleResult(session, ref reader, GameOpcode.InitData, 0),
            GameOpcode.InitData2 => ProcessSimpleResult(session, ref reader, GameOpcode.InitData2, 0),
            GameOpcode.SceneLoad => ProcessSceneLoad(session, ref reader),
            GameOpcode.SceneFinalization => ProcessSimpleResult(
                session, ref reader, GameOpcode.SceneFinalization, 1),
            GameOpcode.SceneData => ProcessSceneData(session, ref reader),
            GameOpcode.TutorialBattleList => ProcessTutorialBattleList(session, ref reader),
            GameOpcode.ClientScriptCompletion => ProcessScriptCompletion(session, ref reader),
            GameOpcode.Notices => ProcessNotices(session, ref reader),
            GameOpcode.BattleResultsData => ProcessBattleResultsData(session, ref reader),
            GameOpcode.BattleResultsStatus => ProcessBattleResultsStatus(session, ref reader),
            GameOpcode.BattleResultsExit => ProcessBattleResultsExit(session, ref reader),
            GameOpcode.SceneControlReady => ProcessSceneControlReady(session),
            GameOpcode.ClientProtocolReport => ProcessClientProtocolReport(session, ref reader),
            _ => LieutenantHouse.SwallowUnknown()
                ? ProcessUnknownProbePacket(rawOpcode, ref reader)
                : throw new InvalidDataException($"Unsupported Game opcode 0x{rawOpcode:X4}.")
        };
        if (reader.Remaining != 0)
            throw new InvalidDataException($"Game opcode 0x{rawOpcode:X4} left {reader.Remaining} unread bytes.");
        response = FirstEntryProtocol.Apply(session, packet, response, _world, _repository, _battleHandoffs, _battlePresentation);
        // testing.houseVisit retail: in a friend's House its 680B, 0B10 and 0C1A carry the friend's furniture.
        if (HouseVisit.On) response = HouseVisit.Apply(session, packet, response, _world, _repository);
        // testing.townForceTable: the force table's rows (count, force id) at 03:01 wire 51, after the chain's 03:01 edits
        // (TownForceTable).
        if (TownForceTable.On) response = TownForceTable.Apply(session, packet, response);
        // testing.progression retail: the QUEST room of a quest battle on the direct way, its descriptor and its way back
        // (Game.Scenario.QuestRoomSession).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) response = Legacy.Server.Game.Scenario.QuestRoomSession.Apply(session, packet, response, _world, _repository);
        // testing.progression retail: a door that leads nowhere gets 680B of the scene itself, the client's door field cleared
        // (Game.Scenario.SceneDoorFallback).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) response = Legacy.Server.Game.Scenario.SceneDoorFallback.Apply(session, packet, response, _world, scene => GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(RequireCharacter(session), scene)));
        // testing.progression retail: the character's own Officer, Status and title (Game.Scenario.RetailProgressPackets).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) response = Legacy.Server.Game.Scenario.RetailProgressPackets.Apply(session, response, _repository); else
        if (CharacterStatus.On) response = CharacterStatus.Apply(session, response);
        // testing.party retail: the party block of the room state 03:01 at wire 50 (PartyRoster); off: K = 1.
        if (Party.On) response = PartyRoster.Apply(session, response);
        // testing.guild retail: the guild block 7105 behind the first GameSync into a town (GuildLogin); off: none.
        if (Guild.On) response = GuildLogin.Apply(session, packet, response, _world, _repository);
        if (NativeFarewellPreparation.TryPrepare(session, packet, response, out var preparedFarewell))
            return preparedFarewell;
        // testing.party / testing.friends retail: no bare 68:19 answer while this connection is asked to join a party or to befriend
        // (SocialEcho).
        if ((Party.On || Friends.On) && SocialEcho.Holds(session, packet, response)) return GameProtocolResult.None;
        return response;
    }

    public bool MayAdmit(GameSessionContext session, ReadOnlySpan<byte> packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (packet.Length != 12 + LoginTicketRegistry.TokenLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.Login ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) != LoginTicketRegistry.TokenLength)
            return false;
        var characterId = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var token = packet[12..];
        return _tickets.Holds(characterId, token) || _gameReturns.Holds(characterId, token, session.RemoteAddress) ||
            CityTeleport.Holds(session, characterId, token);
    }

    private GameProtocolResult ProcessLogin(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var characterId) ||
            !reader.TryReadUInt16(out var tokenLength) ||
            tokenLength != LoginTicketRegistry.TokenLength ||
            reader.Remaining != tokenLength ||
            !reader.TryReadBytes(tokenLength, out var token))
        {
            throw new InvalidDataException("Game-login request has an invalid ticket.");
        }

        var accepted = false;
        var accountId = 0;
        GameReturnAdmission? gameReturn = null;
        if (GameAdmissionPolicy.Lease) GameAdmissionPolicy.Admit(_tickets, _gameReturns, session, characterId, token, ref accepted, ref accountId, ref gameReturn); else
        if (_tickets.TryRedeem(characterId, token, out var ticket) &&
            ticket.CharacterId == characterId &&
            _repository.IsCharacterOwnedBy(ticket.AccountId, characterId))
        {
            accepted = true;
            accountId = ticket.AccountId;
        }
        else if (_gameReturns.TryConsume(
                     characterId,
                     token,
                     session.RemoteAddress,
                     out var returnAdmission) &&
                 _repository.IsCharacterOwnedBy(
                     returnAdmission.AccountId,
                     characterId))
        {
            accepted = true;
            accountId = returnAdmission.AccountId;
            gameReturn = returnAdmission;
        }
        if (BanEnforcement.Active && accepted && BanEnforcement.RefusesGameLogin(session.ConnectionId, characterId, accountId, gameReturn is not null)) accepted = false;
        if (accepted)
        {
            session.AccountId = accountId;
            session.CharacterId = characterId;
            GearSets.BeginLogin(session, gameReturn is null);
            // testing.progression retail: a character stored with the level-4 rows is given the Small House rows once
            // (Scenario.RetailHouse.Reseat).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) Legacy.Server.Game.Scenario.RetailHouse.Reseat(_repository, accountId, characterId);
            session.LoginToken = token.ToArray();
            session.Lieutenants.Reset();
            session.Riding.Reset();
            session.RemountOnSync = false;
            session.VisitCamp = 0;
            CompanionAssignmentStore.Restore(session);
            session.ClickMenuOpen = false;
            session.FirstBattle.Reset();
            session.FirstBattleResults.Reset();
            if (gameReturn?.Destination == GameReturnDestination.Results)
            {
                var results = RequiredScene("battle-results");
                // A city key that ends in 0x0E opens another building and never emits the Results queries.
                if (results.Kind != SceneKind.NativeBattleResults || (results.Key & 0xFF) != 0x1D)
                    throw new InvalidDataException("Battle Results requires the Legacy native-battle-results scene with low type 0x1D.");
                ApplyScene(session, results, results.Spawn);
                var armed = gameReturn.Result is { } result
                    ? session.FirstBattleResults.TryArm(accountId, characterId, results.Key, result)
                    : session.FirstBattleResults.TryArm(characterId, results.Key);
                if (!armed)
                    throw new InvalidOperationException("Battle Results state could not be armed.");
                if (gameReturn.Result is null && CampaignResultsProtocol.TryAttach(session))
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Results of a Campaign battle for character {characterId}.");
                if (gameReturn.Result is null && !CampaignResultsProtocol.TryGet(session, out _) &&
                    ArenaResultsProtocol.TryAttach(session))
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Results of an Arena/Confront battle for character {characterId}.");
            }
            else if (gameReturn?.Destination == GameReturnDestination.House)
            {
                var house = RequiredScene("house");
                ApplyScene(session, house, house.Spawn);
                if (gameReturn.Result is { } result &&
                    !session.FirstBattleResults.TryAcceptHouseReturn(accountId, characterId, house.Key, result))
                {
                    throw new InvalidOperationException("House return result could not be retained.");
                }
            }
            else
            {
                ApplyScene(session, _world.InitialScene, _world.InitialScene.Spawn);
            }
            // A battle return leaves the battle socket open; the client waits for it to close.
            if (gameReturn is not null)
                BattleConnectionRetirement.Retire(characterId, BattleConnectionRetirement.ReturnGrace);
            ConsoleLog.Success(
                $"Game[{session.ConnectionId}] authenticated character {characterId} " +
                $"for account {accountId}; originating Login connection retired.");
        }
        else
        {
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected the one-use login ticket " +
                $"for character {characterId}.");
        }
        return GameProtocolResult.One(GameWireCodec.BuildLogin(sequence, accepted));
    }

    private static GameProtocolResult ProcessHeartbeat(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        if (!reader.TryReadInt32(out var value))
            throw new InvalidDataException("Heartbeat is truncated.");
        // testing.townWeather cycle: 79:01 after the answer in an outdoor scene when the weather or the day changed (TownWeather); off: the
        // answer alone.
        if (TownWeather.Enabled && TownWeather.UpdateForHeartbeat(session) is { } weather) return GameProtocolResult.Aggregate(GameWireCodec.BuildHeartbeat(value), weather); else
        return GameProtocolResult.One(GameWireCodec.BuildHeartbeat(value));
    }

    private GameProtocolResult ProcessRoomState(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        var scene = CurrentScene(session);
        return GameProtocolResult.Aggregate(
            // testing.townWeather cycle: the town's day, minute, clock rate and weather, now the connection's delivery
            // (TownWeather.ForRoomState); off.
            TownWeather.Enabled ? GameWireCodec.BuildRoomState(sequence, DateTime.Now, TownWeather.ForRoomState(session)) :
            GameWireCodec.BuildRoomState(sequence, DateTime.Now),
            GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(character, scene)));
    }

    private GameProtocolResult ProcessGameSync(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var sceneKey))
            throw new InvalidDataException("Game-sync request is truncated.");

        if (session.PendingSceneKey != 0)
        {
            if (session.PendingSceneKey != sceneKey)
                throw new InvalidDataException("Game-sync scene does not match the pending transition.");
            CommitPendingScene(session);
        }
        if (session.CurrentSceneKey != sceneKey || !_world.TryGetScene(sceneKey, out var scene))
            throw new InvalidDataException("Game-sync scene is not active.");
        // A House GameSync: a House without a forge is given a stored Large Forge (template 78, orientation 0xFF); no packet, the House
        // editor's 0B:01 carries the saved rows.
        if (HouseForgeFurniture.Active) HouseForgeFurniture.Grant(_repository, session, scene);
        if (HouseLoomFurniture.Active) HouseLoomFurniture.Grant(_repository, session, scene);
        if (scene.Kind is SceneKind.BattlePreparation or SceneKind.NativeBattleRoom or SceneKind.QuestRoom &&
            !CampaignCouncilProtocol.Admits(session, scene.Key) &&
            !CampaignRoomProtocol.Admits(session, scene.Key) &&
            !ArenaProtocol.Admits(session, scene.Key) &&
            !session.FirstBattle.TryActivatePreparation(session.CharacterId))
        {
            throw new InvalidDataException("Battle-preparation scene was not staged by task 573.");
        }
        // The War Council (application 12) and its front's room (application 9) are panel scenes: no field actors, so no 680F/680E/0B10.
        if (CampaignCouncilProtocol.Admits(session, scene.Key) || CampaignRoomProtocol.Admits(session, scene.Key) ||
            ArenaProtocol.Admits(session, scene.Key))
            return GameProtocolResult.One(GameWireCodec.BuildGameSync(sequence, scene, session.Lieutenants));

        var packets = new List<byte[]> { GameWireCodec.BuildGameSync(sequence, scene, session.Lieutenants) };
        // 7001 populates the native House roster and creates its 03000000|slot actors.
        if (LieutenantHouse.IsHouse(scene.Key))
            packets.Add(LieutenantRosterCodec.Build(0, session.Lieutenants));
        if (scene.StaticNpcScripts.Count > 0)
            packets.Add(GameWireCodec.BuildStaticNpcScripts(scene.StaticNpcScripts));
        if (LieutenantHouse.TryBuildSpawn(out var lieutenantSpawn))
            packets.Add(lieutenantSpawn);
        if (!LieutenantHouse.IsHouse(scene.Key))
        {
            foreach (var sweepSpawn in session.Lieutenants.SweepSpawns(scene.Key))
                packets.Add(sweepSpawn);
            // 680E is a walk order, not a placement.
            foreach (var motion in session.Lieutenants.InitialMotionPackets(session.Spawn, scene.Key))
                packets.Add(motion);
        }
        // Wait for a post-load report before attaching the local player.
        if (LieutenantHouse.TryBuildPlaceInZone(out var placeInZone))
            packets.Add(placeInZone);
        if (LieutenantHouse.TryBuildLieutenantRecord(out var lieutenantRecord))
            packets.Add(lieutenantRecord);
        foreach (var selector in scene.ClientScripts)
        {
            if (session.OutstandingClientScript.HasValue ||
                !session.StartedClientScripts.Add(selector))
            {
                continue;
            }
            session.OutstandingClientScript = selector;
            packets.Add(GameWireCodec.BuildClientScriptStart(selector));
            break;
        }
        return GameProtocolResult.Aggregate([.. packets]);
    }

    private static GameProtocolResult ProcessClientProtocolReport(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        if (!reader.TryReadByte(out var reportKind) ||
            reader.Remaining is <= 0 or > MaximumClientProtocolReportBytes ||
            !reader.TryReadBytes(reader.Remaining, out var reportBytes))
        {
            throw new InvalidDataException("Client protocol report is malformed or oversized.");
        }

        var message = Encoding.UTF8.GetString(reportBytes).TrimEnd('\0');
        var lines = message.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = lines.Length == 0
            ? "<empty>"
            : BoundProtocolReportLine(lines[0]);
        var faultContext = "<not present in this chunk>";
        foreach (var line in lines)
        {
            if (!line.Contains("Eip=0x", StringComparison.OrdinalIgnoreCase))
                continue;
            faultContext = BoundProtocolReportLine(line);
            break;
        }

        // 7F:01 is emitted after the native client catches its own exception.
        var reportType = reportKind == 3
            ? "client crash report"
            : "client diagnostic report";
        ConsoleLog.Warning(
            $"Game[{session.ConnectionId}] {reportType} " +
            $"(Kind: 0x{reportKind:X2}, Bytes: {reportBytes.Length}, " +
            $"Summary: {summary}, FaultContext: {faultContext}).");
        return GameProtocolResult.None;
    }

    private static string BoundProtocolReportLine(string line)
    {
        var bounded = line.AsSpan(0, Math.Min(
            line.Length,
            MaximumClientProtocolReportLineCharacters));
        var result = new StringBuilder(bounded.Length);
        foreach (var character in bounded)
            result.Append(char.IsControl(character) ? ' ' : character);
        return result.ToString();
    }

    private static GameProtocolResult ProcessUnknownProbePacket(ushort rawOpcode, ref NetworkPacketReader reader)
    {
        var raw = reader.Unread.ToArray();
        while (reader.Remaining > 0 && reader.TryReadByte(out _))
        {
        }
        if (Diagnostics.PacketLog.UnknownBounded) Diagnostics.PacketLog.Unknown(rawOpcode, raw); else
        Console.WriteLine(
            $"[trace] swallowed 0x{rawOpcode:X4} ({raw.Length} bytes): {Convert.ToHexString(raw)}");
        return GameProtocolResult.None;
    }

    private static GameProtocolResult ProcessCompanionCommand(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!TryReadPosition(ref reader, out var at) || reader.Remaining != 0)
            throw new InvalidDataException("Companion command must contain exactly one position.");
        if (!session.Riding.TryAcceptCommand(sequence))
            return GameProtocolResult.None;

        var mount = session.Lieutenants.MountTargetFor(session.CurrentSceneKey);
        if (session.PendingSceneKey != 0 || session.MountForbidden || mount == 0 ||
            !session.Lieutenants.IsActiveInScene(mount, session.CurrentSceneKey) ||
            !session.Lieutenants.IsRidingLieutenant(mount))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] refused mount request {sequence}: no eligible active mount.");
            return GameProtocolResult.One(GameWireCodec.BuildMount(
                GameWireCodec.PlayerEntityId, mount, 84, at, 0xFF));
        }

        var mode = session.Mounted ? (byte)0 : (byte)1;
        session.RemountOnSync = false;
        session.Mounted = !session.Mounted;
        // Boarding sends the animal's pose; dismounting sends the player's.
        session.LastPosition = at;
        if (session.Mounted)
            session.Riding.Position = at;
        ConsoleLog.Info($"Game[{session.ConnectionId}] {(session.Mounted ? "mounted" : "dismounted")} " +
            $"{session.Lieutenants.NameFor(mount)} (request {sequence}, mode {mode}).");
        // testing.mountSpeed ride150 / ride180.
        if (MountSpeed.Rule != Legacy.Server.Configuration.MountSpeedTestingRule.Run && mode == 1) return GameProtocolResult.One(GameWireCodec.BuildMount(
            GameWireCodec.PlayerEntityId, mount, MountSpeed.MountField, at, mode)); else
        return GameProtocolResult.One(GameWireCodec.BuildMount(
            GameWireCodec.PlayerEntityId, mount, 84, at, mode));
    }

    private static GameProtocolResult ProcessCompanionMovement(
        GameSessionContext session,
        GameOpcode opcode,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!TryReadPosition(ref reader, out var first))
            throw new InvalidDataException("Companion movement is missing its position.");
        var animal = first;
        if (opcode == GameOpcode.CompanionState)
        {
            if (!reader.TryReadByte(out _))
                throw new InvalidDataException("Companion stop is truncated.");
        }
        else
        {
            if (!reader.TryReadUInt16(out _))
                throw new InvalidDataException("Companion movement is missing its speed.");
            if (opcode == GameOpcode.CompanionAction &&
                (!TryReadPosition(ref reader, out animal) || !reader.TryReadUInt16(out _)))
                throw new InvalidDataException("Combined movement is missing the companion pose or speed.");
            if (!reader.TryReadInt32(out _))
                throw new InvalidDataException("Companion movement is missing its tick.");
        }
        if (reader.Remaining != 0)
            throw new InvalidDataException("Companion movement has trailing bytes.");
        if (!session.Riding.TryAcceptMovement(sequence) || session.PendingSceneKey != 0 ||
            !session.Lieutenants.IsActiveInScene(LieutenantHouse.CompanionEntityId, session.CurrentSceneKey))
            return GameProtocolResult.None;

        // 033A/033B are the owned animal, even while the player is on foot.
        session.Riding.Position = animal;
        if (opcode == GameOpcode.CompanionAction)
            session.LastPosition = first;
        return GameProtocolResult.None;
    }

    private static GameProtocolResult ProcessHouseDataRequest(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var param) ||
            !reader.TryReadByte(out _) ||
            !reader.TryReadInt32(out _))
            throw new InvalidDataException("House data request is truncated.");
        if (reader.Remaining != 0)
            throw new InvalidDataException("House data request has trailing bytes.");
        Console.WriteLine($"[trace] House inventory request (param {param}): unsupported.");
        return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.CompanionExtra, sequence, -1));
    }

    private static GameProtocolResult ProcessHouseRosterRequest(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (reader.Remaining != 0)
            throw new InvalidDataException("House roster request has trailing bytes.");
        return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.HouseDataRequest, sequence, -1));
    }

    private static GameProtocolResult ProcessCompanionPacket(
        GameSessionContext session,
        ref NetworkPacketReader reader,
        int payloadBytes)
    {
        RequireAuthenticated(session);
        for (var i = 0; i < payloadBytes; i++)
        {
            if (!reader.TryReadByte(out _))
                throw new InvalidDataException("Companion packet is truncated.");
        }
        return GameProtocolResult.None;
    }

    private static GameProtocolResult ProcessShortMovement(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        if (!reader.TryReadInt32(out _) ||
            !TryReadPosition(ref reader, out var position))
        {
            throw new InvalidDataException("Short movement update is truncated.");
        }
        session.LastPosition = position;
        if (TracePosition)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] position in scene 0x{session.CurrentSceneKey:X8}: " +
                $"x={position.X} z={position.Z} height={position.Height} heading={position.Heading}");
        }
        return RepositionProbeBodies(session);
    }

    private static GameProtocolResult ProcessFullMovement(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        if (!reader.TryReadInt32(out _) ||
            !TryReadPosition(ref reader, out var position) ||
            !reader.TryReadUInt16(out _) ||
            !reader.TryReadInt32(out _))
        {
            throw new InvalidDataException("Full movement update is truncated.");
        }
        session.LastPosition = position;
        if (TracePosition)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] position in scene 0x{session.CurrentSceneKey:X8}: " +
                $"x={position.X} z={position.Z} height={position.Height} heading={position.Heading}");
        }
        return RepositionProbeBodies(session);
    }

    private static readonly bool TracePosition =
        Environment.GetEnvironmentVariable("LEGACY_TRACEPOS") == "1";

    private static GameProtocolResult RepositionProbeBodies(GameSessionContext session)
    {
        if (session.PendingSceneKey != 0 || session.Mounted || session.Riding.Position is not null ||
            LieutenantHouse.IsHouse(session.CurrentSceneKey) ||
            !session.Lieutenants.IsActiveInScene(LieutenantHouse.CompanionEntityId, session.CurrentSceneKey) ||
            !session.Lieutenants.ShouldReposition())
            return GameProtocolResult.None;
        return GameProtocolResult.One(GameWireCodec.BuildEntityPosition(
            session.Lieutenants.NextRepositionSequence(),
            LieutenantHouse.CompanionEntityId,
            PositionForEntity(session, LieutenantHouse.CompanionEntityId),
            0,
            session.Lieutenants));
    }

    private static SceneSpawn PositionForEntity(GameSessionContext session, int entityId)
    {
        if (entityId == LieutenantHouse.CompanionEntityId && session.Riding.Position is { } companion)
            return companion;
        var position = entityId == GameWireCodec.PlayerEntityId ||
                       entityId is LieutenantHouse.CompanionEntityId or LieutenantHouse.WaitingEntityId
            ? session.LastPosition
            : session.Spawn;
        // The codec adds the animal's spacing offset.
        var offset = session.Lieutenants.XOffsetFor(entityId);
        return position with
        {
            X = (short)Math.Clamp((int)position.X, short.MinValue - offset, short.MaxValue - offset)
        };
    }

    private GameProtocolResult ProcessEntityInfo(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var entityId))
            throw new InvalidDataException("Entity-info request is truncated.");
        return GameProtocolResult.One(
            entityId == GameWireCodec.PlayerEntityId ||
            session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey)
            ? GameWireCodec.BuildEntityInfo(sequence, entityId, character, session.Lieutenants)
            : GameWireCodec.BuildEntityInfoFailure(sequence, entityId));
    }

    private GameProtocolResult ProcessEntityPosition(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var entityId))
            throw new InvalidDataException("Entity-position request is truncated.");
        var positioned =
            entityId == GameWireCodec.PlayerEntityId ||
            session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey);
        return GameProtocolResult.One(GameWireCodec.BuildEntityPosition(
            sequence,
            entityId,
            positioned ? PositionForEntity(session, entityId) : new SceneSpawn(0, 0, 0, 0),
            positioned ? 0 : -1,
            session.Lieutenants,
            applyCompanionOffset: entityId != LieutenantHouse.CompanionEntityId || session.Riding.Position is null));
    }

    private GameProtocolResult ProcessAppearance(
        GameSessionContext session,
        ref NetworkPacketReader reader,
        GameOpcode responseOpcode)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var entityId))
            throw new InvalidDataException("Entity-appearance request is truncated.");
        return GameProtocolResult.One(
            entityId == GameWireCodec.PlayerEntityId ||
            session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey)
            ? GameWireCodec.BuildEntityAppearance(responseOpcode, sequence, entityId, character, session.Lieutenants)
            : GameWireCodec.BuildEntityAppearanceFailure(responseOpcode, sequence, entityId));
    }

    private static GameProtocolResult ProcessSimpleResult(
        GameSessionContext session,
        ref NetworkPacketReader reader,
        GameOpcode opcode,
        int result)
    {
        RequireAuthenticated(session);
        return GameProtocolResult.One(
            GameWireCodec.BuildResult(opcode, ReadSequence(ref reader), result));
    }

    private static GameProtocolResult ProcessFriends(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        return GameProtocolResult.One(GameWireCodec.BuildFriends(ReadSequence(ref reader)));
    }

    private static GameProtocolResult ProcessNotices(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        return GameProtocolResult.One(GameWireCodec.BuildNotices(ReadSequence(ref reader)));
    }

    private static GameProtocolResult ProcessSceneControlReady(GameSessionContext session)
    {
        RequireAuthenticated(session);
        return GameProtocolResult.One(GameWireCodec.BuildSceneControlReady());
    }

    private GameProtocolResult ProcessBattleResultsData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var page) ||
            !reader.TryReadByte(out var mode) ||
            !reader.TryReadUInt16(out var payloadLength) ||
            page != 0 || mode != 0 ||
            payloadLength != FirstBattleResultsCodec.QueryLength ||
            reader.Remaining != payloadLength ||
            !reader.TryReadBytes(payloadLength, out var payload))
        {
            throw new InvalidDataException("Battle Results data request is malformed.");
        }
        foreach (var value in payload)
        {
            if (value != 0)
                throw new InvalidDataException("Battle Results query must be empty.");
        }
        if (ArenaResultsProtocol.TryGet(session, out var arenaResult))
        {
            if (!session.FirstBattleResults.TryAcceptData(
                    session.CharacterId,
                    session.CurrentSceneKey,
                    session.PendingSceneKey,
                    requestId))
            {
                return GameProtocolResult.None;
            }
            ConsoleLog.Info($"Game[{session.ConnectionId}] Arena/Confront Results of match {arenaResult.MatchId}: 64:02 code " +
                $"{(byte)arenaResult.Code}, {(arenaResult.IsVictory ? "victory" : arenaResult.IsDefeat ? "defeat" : "draw")}, " +
                $"K.O.s {arenaResult.Knockouts}, withdrawals {arenaResult.Withdrawals}, honor {arenaResult.Honor}.");
            return GameProtocolResult.One(ArenaResultsProtocol.BuildData(requestId, arenaResult,
                (account, character) => _repository.GetCharacter(account, character)));
        }
        if (CampaignResultsProtocol.TryGet(session, out var campaignResult))
        {
            if (!session.FirstBattleResults.TryAcceptData(
                    session.CharacterId,
                    session.CurrentSceneKey,
                    session.PendingSceneKey,
                    requestId))
            {
                return GameProtocolResult.None;
            }
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign {campaignResult.Campaign} Results: {campaignResult.Outcome}, " +
                $"K.O.s {campaignResult.KnockoutCount}.");
            return GameProtocolResult.One(CampaignResultsProtocol.BuildData(requestId, character, campaignResult));
        }
        // Legacy handoff overloads carry no terminal snapshot.
        var result = session.FirstBattleResults.Result
            ?? throw new InvalidDataException("Battle Results has no authoritative terminal snapshot.");
        if (!session.FirstBattleResults.TryAcceptData(
                session.CharacterId,
                session.CurrentSceneKey,
                session.PendingSceneKey,
                requestId))
        {
            return GameProtocolResult.None;
        }
        // testing.progression retail: the QUEST Results of a quest battle, its row from the battle's record (Game.Scenario.QuestResults).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.QuestResults.TryBuildData(requestId, character, result, out var questResults)) return GameProtocolResult.One(questResults); else
        return GameProtocolResult.One(
            FirstBattleResultsCodec.BuildData(requestId, character, result));
    }

    private static GameProtocolResult ProcessBattleResultsStatus(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var requestId = ReadSequence(ref reader);
        if (!session.FirstBattleResults.TryAcceptStatus(
                session.CharacterId,
                session.CurrentSceneKey,
                session.PendingSceneKey,
                requestId))
        {
            return GameProtocolResult.None;
        }
        if (ArenaResultsProtocol.TryGet(session, out var arenaStatus))
            return GameProtocolResult.One(ArenaResultsProtocol.BuildStatus(requestId, arenaStatus));
        return GameProtocolResult.One(FirstBattleResultsCodec.BuildStatus(requestId));
    }

    private GameProtocolResult ProcessBattleResultsExit(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var selector))
            throw new InvalidDataException("Battle Results exit request is truncated.");
        if (!session.FirstBattleResults.TryAcceptExit(
                session.CharacterId,
                session.CurrentSceneKey,
                session.PendingSceneKey,
                requestId,
                selector))
        {
            return GameProtocolResult.None;
        }
        if (ArenaResultsProtocol.TryGet(session, out _))
        {
            // After an Arena or Confront battle the player goes home, as after the first battle: the House return.
            var arenaHouse = RequiredScene("house");
            if (!_gameReturns.TryArmHouse(session.AccountId, session.CharacterId, session.LoginToken, session.RemoteAddress,
                    session.ConnectionId, TimeSpan.FromMinutes(1), out _))
                ConsoleLog.Warning($"Game[{session.ConnectionId}] House return lease refused after Arena/Confront Results; in-session transition only.");
            ArenaResultsPresence.Leave(session.ConnectionId);
            ArenaResultsProtocol.Detach(session);
            session.FirstBattleResults.Reset();
            StageScene(session, arenaHouse, arenaHouse.Spawn);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Arena/Confront Results closed; back to the House.");
            return GameProtocolResult.Aggregate(FirstBattleResultsCodec.BuildExit(requestId),
                GameWireCodec.BuildSceneTransition(arenaHouse, HouseFurnitureFor(character, arenaHouse)));
        }
        if (CampaignResultsProtocol.TryGet(session, out var campaignResult))
        {
            CampaignResultsProtocol.Detach(session);
            session.FirstBattleResults.Reset();
            byte[]? council = null;
            if (CampaignEntry.World.TryFind(campaignResult.Campaign, out var campaign))
                council = CampaignCouncilProtocol.TryReadmit(session, _world, campaign, campaignResult.ReturnScene,
                    campaignResult.ReturnSpawn);
            if (council is not null)
            {
                ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign Results closed; back to the War Council of Campaign {campaignResult.Campaign}.");
                return GameProtocolResult.Aggregate(FirstBattleResultsCodec.BuildExit(requestId), council);
            }
            var town = _world.TryGetScene(campaignResult.ReturnScene, out var returnScene) ? returnScene : _world.InitialScene;
            var spawn = town.Key == campaignResult.ReturnScene && campaignResult.ReturnSpawn is { } returnSpawn
                ? returnSpawn : town.Spawn;
            StageScene(session, town, spawn);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign Results closed; back to 0x{town.Key:X8}.");
            return GameProtocolResult.Aggregate(FirstBattleResultsCodec.BuildExit(requestId),
                GameWireCodec.BuildSceneTransition(town));
        }
        var house = RequiredScene("house");
        var houseArmed = session.FirstBattleResults.Result is { } result
            ? _gameReturns.TryArmHouse(
                session.AccountId,
                session.CharacterId,
                session.LoginToken,
                session.RemoteAddress,
                session.ConnectionId,
                TimeSpan.FromMinutes(1),
                result,
                out _)
            : _gameReturns.TryArmHouse(
                session.AccountId,
                session.CharacterId,
                session.LoginToken,
                session.RemoteAddress,
                session.ConnectionId,
                TimeSpan.FromMinutes(1),
                out _);
        if (!houseArmed)
        {
            _ = session.FirstBattleResults.TryRollbackExit(requestId);
            return GameProtocolResult.None;
        }
        StageScene(session, house, house.Spawn);
        return GameProtocolResult.Aggregate(
            FirstBattleResultsCodec.BuildExit(requestId),
            GameWireCodec.BuildSceneTransition(house, HouseFurnitureFor(character, house)));
    }

    private static GameProtocolResult ProcessChat(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (reader.Remaining == 0)
            return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.ChatSend, sequence, 0));
        if (!reader.TryReadNullTerminatedUtf8(567, out var message))
            throw new InvalidDataException("Chat request has an invalid string.");
        return GameProtocolResult.One(
            GameWireCodec.BuildChatDisplay(sequence, $"[{session.CharacterId}] {message}"));
    }

    private GameProtocolResult ProcessSceneTaskData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out var interactionMode) ||
            !reader.TryReadInt32(out var target) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Scene-task data request is invalid.");
        }
        if (taskId is LieutenantStatusCommand or 175 or 312)
        {
            if (session.PendingSceneKey != 0 ||
                !session.Lieutenants.IsActiveInScene(target, session.CurrentSceneKey) ||
                (taskId == 312 && (!LieutenantHouse.IsHouse(session.CurrentSceneKey) || session.Mounted)))
                return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskData, sequence, -1));
            Console.WriteLine(
                $"[trace] panel {taskId} for 0x{target:X8} -> {session.Lieutenants.NameFor(target)}");
            if (taskId != 312)
            {
                return GameProtocolResult.One(GameWireCodec.BuildLieutenantStatus(
                    sequence, taskId, session.Lieutenants.NameFor(target), character.Name));
            }
            session.Lieutenants.BeginFarewell(target, sequence);
            var farewellStatus = GameWireCodec.BuildLieutenantStatus(
                sequence, taskId, session.Lieutenants.NameFor(target), character.Name, 1);
            // In House the client owns these bodies: it creates the 03000000|slot actors from the 7001 roster and places them itself.
            return LieutenantHouse.IsHouse(session.CurrentSceneKey)
                ? GameProtocolResult.One(farewellStatus)
                : GameProtocolResult.Aggregate(
                    farewellStatus,
                    GameWireCodec.BuildEntityPosition(
                        0, target, PositionForEntity(session, target), lieutenants: session.Lieutenants));
        }
        if (taskId == 311)
            return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskData, sequence, -1));
        // Memories asks through 10:11 rather than 9:33: it carries 0x0A0B with task 153, where Results and Statistics carry 0x0921.
        if (taskId == WarRecordsMemories)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] returned an empty Memories record for " +
                $"character {character.Id} (Target: 0x{target:X8}).");
            var memories = new NetworkPacketWriter();
            GameWireCodec.WriteOpcode(memories, GameOpcode.SceneTaskData);
            memories.WriteInt32(sequence);
            memories.WriteInt32(0);
            memories.WriteUInt16(taskId);
            memories.WriteUInt16(0);
            return GameProtocolResult.One(memories.ToArray());
        }
        // The Item Shelf's three rows.
        if (taskId is SpecialItemsTask or SupportItemsTask or GemsTask)
        {
            var slots = taskId == GemsTask ? 5 : 110;
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] returned an empty {WarRecordsRowName(taskId)} " +
                $"shelf ({slots} slots) for character {character.Id}.");
            var shelf = new NetworkPacketWriter();
            GameWireCodec.WriteOpcode(shelf, GameOpcode.SceneTaskData);
            shelf.WriteInt32(sequence);
            shelf.WriteInt32(0);
            shelf.WriteUInt16(taskId);
            shelf.WriteByte(0);
            shelf.WriteByte(0);
            for (var slot = 0; slot < slots; slot++)
            {
                shelf.WriteUInt16(0);
                shelf.WriteByte(0);
            }
            return GameProtocolResult.One(shelf.ToArray());
        }
        // Chronicles, the Bookshelf's other row, asks through 10:11 like Memories and does carry a payload.
        if (taskId == ChroniclesTask)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] returned the Chronicles list for " +
                $"character {character.Id} (Target: 0x{target:X8}).");
            var chronicles = new NetworkPacketWriter();
            GameWireCodec.WriteOpcode(chronicles, GameOpcode.SceneTaskData);
            chronicles.WriteInt32(sequence);
            chronicles.WriteInt32(0);
            chronicles.WriteUInt16(taskId);
            chronicles.WriteByte(0);
            chronicles.WriteByte(0);
            chronicles.WriteByte(1);
            chronicles.WriteUInt16(1);
            chronicles.WriteUInt16(0);
            chronicles.WriteUInt16(0);
            chronicles.WriteByte(0);
            chronicles.WriteByte(0x08);
            chronicles.WriteUInt16(0);
            chronicles.WriteByte(0);
            chronicles.WriteByte(0);
            return GameProtocolResult.One(chronicles.ToArray());
        }
        if (taskId is WarRecordsQuestHistory or WarRecordsContribution)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] declined {WarRecordsRowName(taskId)} for " +
                $"character {character.Id} (Target: 0x{target:X8}); no record layout yet.");
            var refusal = new NetworkPacketWriter();
            GameWireCodec.WriteOpcode(refusal, GameOpcode.SceneTaskData);
            refusal.WriteInt32(sequence);
            refusal.WriteInt32(-1);
            refusal.WriteUInt16(taskId);
            return GameProtocolResult.One(refusal.ToArray());
        }
        if (LieutenantHouse.SwallowUnknown() &&
            taskId != WardrobeWireCodec.TaskId &&
            taskId != ArmoryWireCodec.TaskId)
        {
            Console.WriteLine(
                $"[trace] scene task {taskId} requested data (mode {interactionMode}, target 0x{target:X8}).");
            return GameProtocolResult.None;
        }
        if (interactionMode == 0 && (taskId is WardrobeWireCodec.TaskId or ArmoryWireCodec.TaskId) &&
            GearCloset.Portable(session, _world, target))
            interactionMode = ArmoryWireCodec.InteractionMode;
        return taskId switch
        {
            WardrobeWireCodec.TaskId => ProcessWardrobeTaskData(
                session, character, sequence, interactionMode, target),
            ArmoryWireCodec.TaskId => ProcessArmoryTaskData(
                session, character, sequence, interactionMode, target),
            _ => throw new InvalidDataException($"Unsupported scene task {taskId}.")
        };
    }

    private GameProtocolResult ProcessWardrobeTaskData(
        GameSessionContext session,
        Character character,
        int sequence,
        byte interactionMode,
        int target)
    {
        if (session.PendingSceneKey != 0 ||
            interactionMode != WardrobeWireCodec.InteractionMode ||
            !IsWardrobeTarget(session, character, target))
        {
            session.Wardrobe.Clear();
            return GameProtocolResult.One(WardrobeWireCodec.BuildRosterFailure(sequence));
        }

        // testing.progression retail: the rows are the owned gear (Scenario.RetailWardrobe, at most 5 a part, the worn piece first), not
        // the catalog.
        var roster = Legacy.Server.Configuration.ProgressionRules.Retail
            ? Legacy.Server.Game.Scenario.RetailWardrobe.Roster(sequence, character, _repository, _gearCatalog)
            : WardrobeWireCodec.BuildRoster(sequence, character, _gearCatalog);
        if (GearCrafts.InTown) roster = roster with { Packet = GearCrafts.Patch(roster.Packet, _repository, character) };
        session.Wardrobe.Set(
            character.Id,
            session.CurrentSceneKey,
            target,
            character.Gender,
            roster.Groups);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned Wardrobe task 144 for character " +
            $"{character.Id} ({string.Join(",", roster.Groups.Select(static group => group.Length))} rows).");
        return GameProtocolResult.One(roster.Packet);
    }

    private GameProtocolResult ProcessArmoryTaskData(
        GameSessionContext session,
        Character character,
        int sequence,
        byte interactionMode,
        int target)
    {
        if (session.PendingSceneKey != 0 ||
            interactionMode != ArmoryWireCodec.InteractionMode ||
            !IsArmoryTarget(session, character, target))
        {
            session.Armory.Clear();
            return GameProtocolResult.One(ArmoryWireCodec.BuildRosterFailure(sequence));
        }
        if (TestingArsenal.TryArmoryRoster(session, character, sequence, interactionMode, target, _weaponCatalog, out var arsenal))
            return arsenal;

        IReadOnlyList<ArmoryRosterEntry> inventory;
        try
        {
            if (ArmorySlots.Active) { if (character.Weapons.Count > ArmorySlots.Capacity) throw new InvalidDataException($"The character owns {character.Weapons.Count} weapons; testing.armorySlots holds {ArmorySlots.Capacity}."); } else
            if (character.Weapons.Count > ClientWeaponCatalog.ArmoryStorageCapacity)
            {
                throw new InvalidDataException(
                    $"The character owns {character.Weapons.Count} weapons; the starter Legacy " +
                    $"Armory stores {ClientWeaponCatalog.ArmoryStorageCapacity} weapons.");
            }
            if (character.EquippedWeaponInstanceId != 0 &&
                character.Weapons.All(instance =>
                    instance.Id != character.EquippedWeaponInstanceId))
            {
                throw new InvalidDataException(
                    $"Equipped weapon instance {character.EquippedWeaponInstanceId} is not owned.");
            }

            inventory = character.Weapons
                .OrderBy(instance =>
                    instance.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                .ThenBy(instance => instance.Id)
                .Select(instance =>
                {
                    instance.Validate();
                    if (!_weaponCatalog.TryGetReleased(instance.CatalogId, out var definition))
                    {
                        throw new InvalidDataException(
                            $"Owned client weapon {instance.CatalogId} is unavailable or unreleased.");
                    }
                    return new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition);
                })
                .ToArray();
        }
        catch (InvalidDataException exception)
        {
            session.Armory.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] could not build character {character.Id}'s " +
                $"Armory roster: {exception.Message}");
            return GameProtocolResult.One(ArmoryWireCodec.BuildRosterFailure(sequence));
        }

        var roster = ArmoryWireCodec.BuildRoster(sequence, inventory);
        session.Armory.Set(
            character.Id,
            session.CurrentSceneKey,
            target,
            interactionMode,
            roster.WeaponInstanceIdsByToken);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned Armory task 140 for character " +
            $"{character.Id} ({inventory.Count} owned weapon row(s), equipped {character.WeaponId}).");
        return GameProtocolResult.One(roster.Packet);
    }

    /// <summary>Answers a War Records panel.</summary>
    private GameProtocolResult ProcessTitleListData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out _) ||
            !reader.TryReadInt32(out var target) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Title-list request is invalid.");
        }
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned an empty Title list for character " +
            $"{character.Id} (Task: {taskId}, Target: 0x{target:X8}).");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.TitleListData);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        return GameProtocolResult.One(writer.ToArray());
    }

    private GameProtocolResult ProcessWarRecordsData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadInt32(out var target) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("War Records request is invalid.");
        }
        // Results and Statistics both take this record.
        if (taskId is not (WarRecordsResults or WarRecordsStatistics))
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] returned an empty {WarRecordsRowName(taskId)} " +
                $"record set for character {character.Id} (Target: 0x{target:X8}).");
            var empty = new NetworkPacketWriter();
            empty.WriteUInt16((ushort)GameOpcode.WarRecordsData);
            empty.WriteInt32(requestId);
            empty.WriteInt32(0);
            return GameProtocolResult.One(empty.ToArray());
        }
        // Every count is a truthful zero for a character that has not been to battle.
        var campaign = (_repository as ICampaignRecordRepository)?.GetCampaignRecord(character.AccountId, character.Id);
        var record = new WarRecordsWireCodec.BattleRecord(
            PlayTimeMinutes: (campaign?.PlaySeconds ?? 0) / 60,
            Sorties: campaign?.Sorties ?? 0,
            SortieVictories: campaign?.Victories ?? 0,
            SortieDefeats: campaign?.Defeats ?? 0,
            CampaignSorties: (ushort)Math.Min(ushort.MaxValue, campaign?.Sorties ?? 0),
            CampaignVictories: (ushort)Math.Min(ushort.MaxValue, campaign?.Victories ?? 0),
            CampaignDefeats: (ushort)Math.Min(ushort.MaxValue, campaign?.Defeats ?? 0),
            UnificationVictories: 0);
        record = ArenaStatistics.WithPvp(record, _repository, character);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned the {WarRecordsRowName(taskId)} record " +
            $"for character {character.Id} ({character.Name}, Target: 0x{target:X8}).");
        return GameProtocolResult.One(
            WarRecordsWireCodec.Build(requestId, character, record, ArenaStatistics.Recent(_repository, session, character)));
    }

    /// <summary>Answers the two War Records rows that ask on an opcode of their own.</summary>
    private GameProtocolResult ProcessWarRecordsPage(
        GameSessionContext session,
        GameOpcode opcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var target) || reader.Remaining != 0)
            throw new InvalidDataException($"0x{(ushort)opcode:X4} request is invalid.");
        if (opcode == GameOpcode.DomesticContributionData)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] returned the Domestic Contribution page for " +
                $"character {character.Id} ({character.Name}, Target: 0x{target:X8}).");
            return GameProtocolResult.One(
                DomesticContributionWireCodec.Build(opcode, requestId, character));
        }
        var page = opcode == GameOpcode.QuestHistoryData
            ? "Quest History"
            : "Chronicles Record";
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] answered {page} with result 0 for " +
            $"character {character.Id} (Target: 0x{target:X8}).");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        return GameProtocolResult.One(writer.ToArray());
    }

    private const ushort WarRecordsResults = 151;
    private const ushort WarRecordsStatistics = 216;
    private const ushort WarRecordsMemories = 153;
    private const ushort ChroniclesTask = 294;
    private const ushort SpecialItemsTask = 230;
    private const ushort SupportItemsTask = 231;
    private const ushort GemsTask = 224;
    private const ushort WarRecordsQuestHistory = 207;
    private const ushort WarRecordsContribution = 208;

    /// <summary>The row's own label, out of the client's command registry.</summary>
    private static string WarRecordsRowName(ushort taskId) => taskId switch
    {
        SpecialItemsTask => "Special Items",
        SupportItemsTask => "Support Items",
        GemsTask => "Gems",
        151 => "Results",
        216 => "Statistics",
        153 => "Memories",
        207 => "Quest History",
        208 => "Domestic Contribution",
        _ => "task " + taskId.ToString()
    };

    private GameProtocolResult ProcessLieutenantAcknowledge(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var slot) || reader.Remaining != 0)
            throw new InvalidDataException("Lieutenant farewell confirmation must contain exactly one slot.");
        // Native negative data callbacks can close a panel before checking the sequence.
        if (!session.Lieutenants.CanConfirmFarewell(sequence))
            return GameProtocolResult.None;
        // A farewell scene that never reports completion would otherwise leave the previous body waiting forever.
        var stalled = session.PendingFarewellRemoval;
        session.PendingFarewellRemoval = 0;
        var farewell = 0;
        var accepted = session.PendingSceneKey == 0 && !session.Mounted &&
            session.Lieutenants.TryTakeFarewell(slot, sequence, session.CurrentSceneKey, out farewell);
        // The acknowledgement byte is a confirmation on this client, not a slot.
        if (!accepted && ClientScriptArguments.FarewellByteIsConfirmation &&
            slot == 1 && session.PendingSceneKey == 0 && !session.Mounted &&
            session.Lieutenants.FarewellEntityId is var pending && pending != 0 &&
            session.Lieutenants.IsActiveInScene(pending, session.CurrentSceneKey))
        {
            farewell = session.Lieutenants.TakeFarewell();
            accepted = farewell != 0;
        }
        if (!accepted)
        {
            // Each condition is reported separately: the refusal is otherwise indistinguishable from a stale acknowledgement in the log.
            Console.WriteLine(
                $"[trace] farewell refused (Slot: {slot}, Sequence: {sequence}, " +
                $"Pending: 0x{session.PendingSceneKey:X8}, Mounted: {session.Mounted}, " +
                $"Saying goodbye to: 0x{session.Lieutenants.FarewellEntityId:X8}, " +
                $"Its index: {session.Lieutenants.SweepIndex(session.Lieutenants.FarewellEntityId)}, " +
                $"Scene: 0x{session.CurrentSceneKey:X8}).");
            // The roster as this session advertised it, so the number the client answered with can be matched against both the record slot
            // and the position of each entry in the list.
            var roster = LieutenantHouse.SweepEntityIds().ToArray();
            for (var position = 0; position < roster.Length; position++)
            {
                var animal = roster[position];
                Console.WriteLine(
                    $"[trace]   position {position}: 0x{animal:X8} " +
                    $"index {session.Lieutenants.SweepIndex(animal)} " +
                    $"\"{session.Lieutenants.NameFor(animal)}\" " +
                    $"active={session.Lieutenants.IsActiveInScene(animal, session.CurrentSceneKey)}");
            }
            return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskData, sequence, -1));
        }
        // 091F responses are ignored by this client.
        var acknowledgement = GameWireCodec.BuildLieutenantStatus(
            sequence, 312, session.Lieutenants.NameFor(farewell), character.Name);
        session.Lieutenants.Dismiss(farewell);
        CompanionAssignmentStore.Save(session);
        session.Riding.ClearBody();
        // A farewell scene has to run while the body still exists: command 20 resolves the handle it was handed and does nothing once the
        // entity is removed.
        if (ClientScriptArguments.FarewellSelector is { } farewellSelector &&
            !session.OutstandingClientScript.HasValue)
        {
            session.OutstandingClientScript = farewellSelector;
            session.PendingFarewellRemoval = farewell;
            Console.WriteLine(
                $"[trace] farewell closed; scene {farewellSelector} on 0x{farewell:X8}, removal deferred" +
                (stalled != 0 ? $"; flushing stalled 0x{stalled:X8}" : string.Empty) + ".");
            // The scene leads.
            var frames = new List<byte[]>
            {
                ClientScriptArguments.BuildStartWithEntity(
                    farewellSelector, ClientScriptArguments.EntitySlot ?? 0, farewell),
                acknowledgement
            };
            if (stalled != 0)
                frames.Add(GameWireCodec.BuildEntityRemoval(stalled));
            return new GameProtocolResult([.. frames.Select(GameOutboundFrame.One)]);
        }
        Console.WriteLine($"[trace] farewell closed; removing 0x{farewell:X8}.");
        return GameProtocolResult.Aggregate(
            acknowledgement,
            GameWireCodec.BuildEntityRemoval(farewell),
            LieutenantRosterCodec.Build(0, session.Lieutenants));
    }

    private const ushort LieutenantStatusCommand = 174;

    private static bool IsLieutenantAction(ushort taskId) => taskId is
        LieutenantStatusCommand or 175 or 309 or 310 or 311 or 312 or 399;

    private static GameProtocolResult ProcessLieutenantAction(
        GameSessionContext session, int sequence, ushort taskId, byte mode, int target)
    {
        var active = session.PendingSceneKey == 0 &&
            session.Lieutenants.IsActiveInScene(target, session.CurrentSceneKey);
        var inHouse = LieutenantHouse.IsHouse(session.CurrentSceneKey);
        var tamed = session.Lieutenants.CharFlagFor(target) is >= 20 and <= 26;
        var permitted = active && (taskId switch
        {
            LieutenantStatusCommand or 175 => true,
            309 => inHouse && tamed && !session.Mounted,
            310 => inHouse && !session.Mounted &&
                   session.Lieutenants.SweepIndex(target) == session.Lieutenants.CompanionSlot,
            // Farewell is confirmed by correlated 0A0B/091F, not task action.
            312 => false,
            399 => inHouse && !session.Mounted && session.Lieutenants.IsRidingLieutenant(target),
            _ => false
        });
        if (permitted)
        {
            switch (taskId)
            {
                case 309:
                    permitted = session.Lieutenants.AssignBodyguard(target);
                    session.Riding.ClearBody();
                    session.Lieutenants.ClearFarewell();
                    break;
                case 310:
                    // Native Wait uses the same House/Garden panel as selection.
                    session.Riding.ClearBody();
                    session.Lieutenants.ClearBodyguard();
                    session.Lieutenants.ClearRiding();
                    session.Lieutenants.ClearWaiting();
                    session.Lieutenants.ClearFarewell();
                    break;
                case 399:
                    permitted = session.Lieutenants.SelectRiding(target);
                    session.Riding.ClearBody();
                    session.Lieutenants.ClearFarewell();
                    break;
            }
        }
        if (permitted && taskId is 309 or 310 or 399)
            CompanionAssignmentStore.Save(session);
        ConsoleLog.Info($"Game[{session.ConnectionId}] lieutenant task {taskId}, mode {mode}, " +
            $"target 0x{target:X8}: {(permitted ? "accepted" : "refused")}.");
        var answer = permitted
            ? GameWireCodec.BuildSceneTaskPanelData(sequence, taskId, [0, 1, 0])
            : GameWireCodec.BuildResult(GameOpcode.SceneTaskAction, sequence, -1);
        var outgoing = new List<byte[]> { answer };
        // Answer first: it clears the client's request latch before menu close.
        if (session.ClickMenuOpen)
        {
            session.ClickMenuOpen = false;
            outgoing.Add(ClickMenu.Close());
        }
        return GameProtocolResult.Aggregate([.. outgoing]);
    }

    private GameProtocolResult ProcessSceneTaskAction(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out var interactionMode) ||
            !reader.TryReadInt32(out var target))
            throw new InvalidDataException("Scene-task action header is invalid.");

        if (IsLieutenantAction(taskId))
        {
            // The native lieutenant action is exactly eleven body bytes.
            if (reader.Remaining != 0 &&
                (!reader.TryReadUInt16(out var length) || length != 0 || reader.Remaining != 0))
                throw new InvalidDataException("Lieutenant action has an invalid selection payload.");
            return ProcessLieutenantAction(session, sequence, taskId, interactionMode, target);
        }

        ReadOnlySpan<byte> payload = [];
        if (reader.Remaining != 0 &&
            (!reader.TryReadUInt16(out var payloadLength) ||
             reader.Remaining != payloadLength ||
             !reader.TryReadBytes(payloadLength, out payload)))
            throw new InvalidDataException("Scene-task action selection is invalid.");
        if (interactionMode == 0 && (taskId is WardrobeWireCodec.TaskId or ArmoryWireCodec.TaskId) &&
            GearCloset.Portable(session, _world, target))
            interactionMode = ArmoryWireCodec.InteractionMode;
        return taskId switch
        {
            // testing.displaySettings saved: task 27 keeps the nine settings bytes (ClientDisplaySettings); nameOnly: -1.
            27 when ClientDisplaySettings.Rule == Legacy.Server.Configuration.DisplaySettingsTestingRule.Saved => ClientDisplaySettings.Save(session, sequence, payload),
            WardrobeWireCodec.TaskId => ProcessWardrobeTaskAction(
                session, character, sequence, interactionMode, target, payload),
            ArmoryWireCodec.TaskId => ProcessArmoryTaskAction(
                session, character, sequence, interactionMode, target, payload),
            _ => GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskAction, sequence, -1))
        };
    }

    private GameProtocolResult ProcessWardrobeTaskAction(
        GameSessionContext session,
        Character character,
        int sequence,
        byte interactionMode,
        int target,
        ReadOnlySpan<byte> selections)
    {
        if (selections.Length != ClientGearCatalog.GroupCount)
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        if (interactionMode != WardrobeWireCodec.InteractionMode ||
            ContainsOutOfRangeWardrobeSelection(selections) ||
            session.PendingSceneKey != 0 ||
            !IsWardrobeTarget(session, character, target) ||
            !session.Wardrobe.TryResolve(
                session.CharacterId,
                session.CurrentSceneKey,
                target,
                selections,
                out var rosterGender,
                out var equipmentIds) ||
            rosterGender != character.Gender)
        {
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }

        for (var group = 0; group < equipmentIds.Length; group++)
        {
            // testing.progression retail: an owned piece of any +level the client can draw (the rows were the owned gear); else a catalog
            // row of +0.
            if (equipmentIds[group] != 0 &&
                !(Legacy.Server.Configuration.ProgressionRules.Retail
                    ? _gearCatalog.IsWearable(equipmentIds[group], (ClientGearCategory)group, character.Gender)
                    : _gearCatalog.IsAllowed(
                    equipmentIds[group],
                    (ClientGearCategory)group,
                    character.Gender)))
            {
                return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
            }
        }
        // testing.progression retail: a worn piece the action takes off (Remove, selection 0) or replaces stays owned, in the same save.
        if ((Legacy.Server.Configuration.ProgressionRules.Retail && SpoilsStore.Of(_repository) is { } ownedGear
                ? ownedGear.TryWearOwned(CharacterProgressIdentity.Of(character), equipmentIds)
                : _repository.UpdateCharacterEquipment(
                session.AccountId,
                session.CharacterId,
                equipmentIds)) is null)
        {
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }

        session.Wardrobe.Clear();
        ConsoleLog.Success(
            $"Game[{session.ConnectionId}] saved Wardrobe equipment for character " +
            $"{session.CharacterId}: {string.Join(',', equipmentIds)}.");
        return GameProtocolResult.Aggregate(
            WardrobeWireCodec.BuildActionSuccess(sequence, character.Gender),
            WardrobeWireCodec.BuildAppearanceInvalidation());
    }

    private GameProtocolResult ProcessArmoryTaskAction(
        GameSessionContext session,
        Character character,
        int sequence,
        byte interactionMode,
        int target,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 1)
        {
            session.Armory.Clear();
            return GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
        }
        var token = payload[0];
        if (token is 0 or ArmoryWireCodec.EndMarker or byte.MaxValue ||
            interactionMode != ArmoryWireCodec.InteractionMode ||
            session.PendingSceneKey != 0 ||
            !IsArmoryTarget(session, character, target))
        {
            session.Armory.Clear();
            return GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
        }
        if (!session.Armory.TryConsume(
                character.Id,
                session.CurrentSceneKey,
                target,
                interactionMode,
                token,
                out var weaponInstanceId))
        {
            return GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
        }
        if (TestingArsenal.TryEquip(session, character, sequence, weaponInstanceId, _repository, _weaponCatalog, out var arsenal))
            return arsenal;
        var weaponInstance = character.Weapons.FirstOrDefault(candidate =>
            candidate.Id == weaponInstanceId);
        if (weaponInstance is null ||
            !_weaponCatalog.TryGetReleased(weaponInstance.CatalogId, out _) ||
            _repository.EquipOwnedWeapon(
                session.AccountId,
                character.Id,
                weaponInstanceId) is null)
        {
            return GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
        }

        ConsoleLog.Success(
            $"Game[{session.ConnectionId}] equipped Armory weapon instance {weaponInstanceId} " +
            $"(catalog {weaponInstance.CatalogId}) for character {character.Id}.");
        return GameProtocolResult.Aggregate(
            ArmoryWireCodec.BuildActionSuccess(sequence),
            ArmoryWireCodec.BuildAppearanceInvalidation());
    }

    private static bool ContainsOutOfRangeWardrobeSelection(ReadOnlySpan<byte> selections)
    {
        foreach (var selection in selections)
        {
            if (selection > ClientGearCatalog.RowsPerGroup)
                return true;
        }
        return false;
    }

    /// <summary>The three Desk panels.</summary>
    private GameProtocolResult ProcessMailInbox(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadMailRequest(ref reader);
        var lines = MailBox.Inbox(character.Id);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned the Inbox for character " +
            $"{character.Id} ({lines.Count} message(s)).");
        return GameProtocolResult.One(MailWireCodec.BuildInbox(requestId, lines));
    }

    private GameProtocolResult ProcessMailOutbox(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadMailRequest(ref reader);
        var lines = MailBox.Outbox(character.Id);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned the Outbox for character " +
            $"{character.Id} ({lines.Count} message(s)).");
        return GameProtocolResult.One(MailWireCodec.BuildOutbox(requestId, lines));
    }

    private GameProtocolResult ProcessMailCompose(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadMailRequest(ref reader);
        var recipients = MailBox.Recipients(_repository.GetCharacters(session.AccountId));
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned the New Message list for character " +
            $"{character.Id} ({recipients.Count} recipient(s)).");
        return GameProtocolResult.One(MailWireCodec.BuildRecipients(requestId, recipients));
    }

    /// <summary>Opening one message.</summary>
    private GameProtocolResult ProcessMailBody(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        var messageId = 0;
        if (reader.TryReadUInt16(out _) && reader.TryReadByte(out _) &&
            reader.TryReadInt32(out _))
        {
            reader.TryReadInt32(out messageId);
        }
        while (reader.Remaining > 0 && reader.TryReadByte(out _))
        {
        }
        var message = MailBox.Find(character.Id, messageId);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] opened message {messageId} for character " +
            $"{character.Id} ({(message is null ? "not in this mailbox" : message.Subject)}).");
        return GameProtocolResult.One(MailWireCodec.BuildBody(
            requestId, messageId, message?.Body ?? string.Empty));
    }

    /// <summary>Opening a message from the Outbox.</summary>
    private GameProtocolResult ProcessMailSentBody(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        var messageId = 0;
        if (reader.TryReadUInt16(out _) && reader.TryReadByte(out _) &&
            reader.TryReadInt32(out _))
        {
            reader.TryReadInt32(out messageId);
        }
        while (reader.Remaining > 0 && reader.TryReadByte(out _))
        {
        }
        var message = MailBox.Find(character.Id, messageId);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] opened sent message {messageId} for character " +
            $"{character.Id} ({(message is null ? "not in this mailbox" : message.Subject)}).");
        return GameProtocolResult.One(
            MailWireCodec.BuildSentBody(requestId, message?.Body ?? string.Empty));
    }

    private GameProtocolResult ProcessMailDiscard(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        var messageId = 0;
        if (reader.TryReadUInt16(out _) && reader.TryReadByte(out _) &&
            reader.TryReadInt32(out _))
        {
            reader.TryReadInt32(out messageId);
        }
        while (reader.Remaining > 0 && reader.TryReadByte(out _))
        {
        }
        var removed = MailBox.Discard(character.Id, messageId);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] discarded message {messageId} for character " +
            $"{character.Id} ({(removed ? "removed" : "not in this mailbox")}).");
        return GameProtocolResult.One(MailWireCodec.BuildDiscardResult(requestId,
            removed ? MailWireCodec.DiscardAccepted : -2001));
    }

    /// <summary>Send, on the compose screen.</summary>
    private GameProtocolResult ProcessMailSend(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadSequence(ref reader);
        var parsed = MailWireCodec.TryReadSend(ref reader, out var request, out var recipientCount);
        reader.TryReadBytes(reader.Remaining, out _);
        if (!parsed || request is null)
            throw new InvalidDataException("Mail send has an invalid recipient list or text payload.");

        var known = _repository.GetCharacters(session.AccountId);
        var addressed = new List<(int Id, string Name)>();
        foreach (var id in request.Recipients)
        {
            var name = known.FirstOrDefault(candidate => candidate.Id == id)?.Name;
            if (name is null)
            {
                return GameProtocolResult.One(
                    MailWireCodec.BuildSendResult(requestId, recipientCount, accepted: false));
            }
            addressed.Add((id, name));
        }
        var delivered = MailBox.Deliver(character.Id, character.Name, addressed,
            request.Subject, request.Body);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] {(delivered ? "delivered" : "rejected")} mail " +
            $"from character {character.Id} to {recipientCount} recipient(s).");
        return GameProtocolResult.One(
            MailWireCodec.BuildSendResult(requestId, recipientCount, delivered));
    }

    /// <summary>The Inbox asks a second time once it has its list, and this is the answer it is holding the game open for.</summary>
    private GameProtocolResult ProcessMailPanelRequest(
        GameSessionContext session,
        ushort rawOpcode,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var requestId = ReadMailRequest(ref reader);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] released the Desk panel for character " +
            $"{character.Id} (Request: {requestId}).");
        return GameProtocolResult.One(MailWireCodec.BuildPanelResult(requestId));
    }

    /// <summary>Every Desk request opens with the request id.</summary>
    private static int ReadMailRequest(ref NetworkPacketReader reader)
    {
        var requestId = ReadSequence(ref reader);
        while (reader.Remaining > 0 && reader.TryReadByte(out _))
        {
        }
        return requestId;
    }

    private GameProtocolResult ProcessSceneObjectInteraction(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var target))
            throw new InvalidDataException("Scene-object interaction is truncated.");
        session.Wardrobe.Clear();
        session.Armory.Clear();
        session.FurnitureStorage.Clear();
        session.GardenShed.Clear();
        short task = -1;
        var template = 0;
        var slot = target & 0x00FFFFFF;
        var scene = CurrentScene(session);
        if (session.PendingSceneKey == 0 &&
            target == FurnitureStorageWireCodec.Target &&
            scene.Kind == SceneKind.House)
        {
            task = checked((short)FurnitureStorageWireCodec.TaskId);
            session.FurnitureStorage.Issue(
                session.CharacterId,
                session.CurrentSceneKey,
                target);
        }
        else if (session.PendingSceneKey == 0 &&
            target == GardenShedWireCodec.Target &&
            scene.Kind == SceneKind.Type4 &&
            string.Equals(scene.Id, GardenShedWireCodec.SceneId, StringComparison.Ordinal))
        {
            task = checked((short)GardenShedWireCodec.TaskId);
            session.GardenShed.Issue(
                session.CharacterId,
                session.CurrentSceneKey,
                target);
        }
        else if ((target & unchecked((int)0xFF000000)) == 0x01000000 &&
            slot < byte.MaxValue &&
            HouseFurnitureFor(character, scene)?.FirstOrDefault(item =>
                item.Slot == slot && item.Orientation != HouseFurnitureItem.StoredOrientation) is { } item)
        {
            template = item.TemplateId;
            // Every piece of furniture that has rows opens its menu.
            task = -1;
        }
        if (template != 0)
        {
            ConsoleLog.Info(
                $"Game[{session.ConnectionId}] clicked {ClickMenu.NameForTemplate(template)} " +
                $"(Target: 0x{target:X8}, Slot: {slot}, Task: {task}).");
        }
        // Furniture the client has no task panel for opens its row menu instead.
        var rows = template == 5 && !_weaponCatalog.IsEmpty
            ? ClickMenu.ArmoryRows
            : ClickMenu.FurnitureRows(template);
        // A placed Forge, Heavy Forge, Large Forge or Masters Forge opens Add Element.
        if (HouseForge.RowsFor(template) is { } forgeRows) rows = forgeRows;
        if (HouseLoom.RowsFor(template) is { } loomRows) rows = loomRows;
        // Under testing.weaponShop the Armory offers Discard beside Equip.
        if (WeaponShop.Active && template == 5 && rows is not null) rows = WeaponShop.ArmoryRows;
        if (HouseLoomDye.RowsFor(template) is { } dyeRows) rows = dyeRows;
        if (HouseLoomSew.RowsFor(template) is { } sewRows) rows = sewRows;
        if (task < 0 && rows is not null)
        {
            session.ClickMenuOpen = true;
            return GameProtocolResult.One(ClickMenu.Build(sequence, rows));
        }
        // The Communal Forge and the Communal Loom of a Market open their own rows (testing.communal).
        if (CityCommunal.On && CityCommunal.TryOpen(session, scene, sequence, target, out var communal)) return communal;
        return GameProtocolResult.One(
            GameWireCodec.BuildSceneInteractionCompletion(sequence, target, task));
    }

    private GameProtocolResult ProcessGardenShedOpen(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var context) ||
            !reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out var interactionMode) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Garden Shed open request is invalid.");
        }

        var scene = CurrentScene(session);
        var phase = session.GardenShed.PhaseName;
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.Type4 &&
            string.Equals(scene.Id, GardenShedWireCodec.SceneId, StringComparison.Ordinal) &&
            session.GardenShed.TryAcceptOpen(
                session.CharacterId,
                scene.Key,
                context,
                taskId,
                interactionMode);
        if (!accepted)
        {
            session.GardenShed.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected Garden Shed open " +
                $"(Context: 0x{context:X8}, Task: {taskId}, Mode: {interactionMode}, " +
                $"Scene: 0x{scene.Key:X8}, Phase: {phase}).");
            return GameProtocolResult.One(GardenShedWireCodec.BuildOpenFailure(sequence));
        }

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] opened Garden Shed task {taskId} for character " +
            $"{session.CharacterId} (Context: 0x{context:X8}, Mode: {interactionMode}); " +
            "awaiting Garden Shed initialization (09:2D).");

        // The successful listener invokes the task callback twice.
        return GameProtocolResult.One(GardenShedWireCodec.BuildOpenSuccess(sequence));
    }

    private GameProtocolResult ProcessGardenShedInitialize(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var context) ||
            !reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out var interactionMode) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Garden Shed initialize request is invalid.");
        }

        var scene = CurrentScene(session);
        var phase = session.GardenShed.PhaseName;
        var enterManagement = false;
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.Type4 &&
            string.Equals(scene.Id, GardenShedWireCodec.SceneId, StringComparison.Ordinal) &&
            session.GardenShed.TryAcceptInitialize(
                session.CharacterId,
                scene.Key,
                context,
                taskId,
                interactionMode,
                out enterManagement);
        if (!accepted)
        {
            session.GardenShed.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected Garden Shed initialization " +
                $"(Context: 0x{context:X8}, Task: {taskId}, Mode: {interactionMode}, " +
                $"Scene: 0x{scene.Key:X8}, Phase: {phase}).");
            return GameProtocolResult.One(GardenShedWireCodec.BuildInitializeFailure(sequence));
        }

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] initialized Garden Shed task {taskId} for " +
            $"character {session.CharacterId} (Garden: 0x{scene.Key:X8}, " +
            $"EnterManagement: {enterManagement}).");
        if (enterManagement)
        {
            // Complete the task, arm the management gate, then reload Garden.
            return GameProtocolResult.Aggregate(
                GardenShedWireCodec.BuildInitializeSuccess(sequence),
                GardenShedWireCodec.BuildManagementEntryEvent(),
                GameWireCodec.BuildSceneTransition(scene));
        }

        // Reactivation inside an already active editor only refreshes rows.
        return GameProtocolResult.One(
            GardenShedWireCodec.BuildInitializeSuccess(sequence));
    }

    private GameProtocolResult ProcessGardenShedCancel(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var taskId) ||
            !reader.TryReadByte(out var interactionMode) || reader.Remaining != 0)
        {
            throw new InvalidDataException("Garden Shed cancel request is invalid.");
        }

        var scene = CurrentScene(session);
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.Type4 &&
            string.Equals(scene.Id, GardenShedWireCodec.SceneId, StringComparison.Ordinal) &&
            session.GardenShed.TryCancel(
                session.CharacterId, scene.Key, taskId, interactionMode);
        if (!accepted)
        {
            // No reply decoder exists for 09:2E.
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] ignored Garden Shed cancel " +
                $"(Sequence: {sequence}, Task: {taskId}, Mode: {interactionMode}, " +
                $"Scene: 0x{scene.Key:X8}, Phase: {session.GardenShed.PhaseName}).");
            if (Legacy.Server.Game.Scenario.HouseEditorCancel.ReleasesShed(session, scene)) return GameProtocolResult.One(GameWireCodec.BuildSceneTransition(scene)); else
            return GameProtocolResult.None;
        }

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] canceled Garden Shed for character " +
            $"{session.CharacterId}; returning to normal Garden (0x{scene.Key:X8}).");
        return GameProtocolResult.One(GameWireCodec.BuildSceneTransition(scene));
    }

    private GameProtocolResult ProcessHouseFurnitureSelect(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var context) || reader.Remaining != 0)
        {
            throw new InvalidDataException("House-furniture selection request is invalid.");
        }

        var phase = session.FurnitureStorage.PhaseName;
        var scene = CurrentScene(session);
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryAcceptSelection(
                session.CharacterId,
                session.CurrentSceneKey,
                context);
        if (!accepted)
        {
            session.FurnitureStorage.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected House furniture selection " +
                $"(Sequence: {sequence}, Context: 0x{context:X8}, Scene: 0x{scene.Key:X8}, " +
                $"Pending: 0x{session.PendingSceneKey:X8}, Phase: {phase}).");
            return GameProtocolResult.One(
                FurnitureStorageWireCodec.BuildSelectionFailure(sequence));
        }

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] authorized House furniture selection for character " +
            $"{session.CharacterId} (Context: 0x{context:X8}, Task: {FurnitureStorageWireCodec.TaskId}).");
        return GameProtocolResult.One(
            FurnitureStorageWireCodec.BuildSelectionSuccess(sequence));
    }

    private GameProtocolResult ProcessHouseFurnitureData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var context) || reader.Remaining != 0)
        {
            throw new InvalidDataException("House-furniture data request is invalid.");
        }

        var phase = session.FurnitureStorage.PhaseName;
        var scene = CurrentScene(session);
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryAcceptData(
                session.CharacterId,
                session.CurrentSceneKey,
                context);
        if (!accepted)
        {
            session.FurnitureStorage.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected House furniture data request " +
                $"(Sequence: {sequence}, Context: 0x{context:X8}, Scene: 0x{scene.Key:X8}, " +
                $"Pending: 0x{session.PendingSceneKey:X8}, Phase: {phase}).");
            return GameProtocolResult.One(
                FurnitureStorageWireCodec.BuildDataFailure(sequence));
        }

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] entering House furniture editor for " +
            $"character {session.CharacterId} (Context: 0x{context:X8}, " +
            $"House: 0x{scene.Key:X8}, awaiting 0B:01).");

        // The task must consume 09:1C before the transition replaces it.
        return GameProtocolResult.Aggregate(
            FurnitureStorageWireCodec.BuildDataSuccess(sequence),
            FurnitureStorageWireCodec.BuildEditorEntryEvent(),
            GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(character, scene)));
    }

    private GameProtocolResult ProcessHouseFurnitureBootstrap(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (reader.Remaining != 0)
            throw new InvalidDataException("House-furniture bootstrap request is invalid.");
        var phase = session.FurnitureStorage.PhaseName;
        var scene = CurrentScene(session);
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryAcceptBootstrap(character.Id, scene.Key);
        if (!accepted)
        {
            session.FurnitureStorage.Clear();
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] rejected House furniture bootstrap " +
                $"(Scene: 0x{scene.Key:X8}, Pending: 0x{session.PendingSceneKey:X8}, Phase: {phase}).");
            return GameProtocolResult.One(
                GameWireCodec.BuildResult(GameOpcode.HouseFurnitureBootstrap, sequence, -1));
        }
        var packet = GameWireCodec.BuildHouseFurnitureBootstrap(
            sequence, scene, HouseFurnitureFor(character, scene) ?? []);
        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] returned House furniture bootstrap for character " +
            $"{character.Id} (House: 0x{scene.Key:X8}, Bytes: {packet.Length}).");
        return GameProtocolResult.One(packet);
    }

    private GameProtocolResult ProcessHouseFurnitureCancel(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        _ = ReadSequence(ref reader);
        if (reader.Remaining != 0)
            throw new InvalidDataException("House-furniture cancel request is invalid.");
        var scene = CurrentScene(session);
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryCancel(
                session.CharacterId,
                session.CurrentSceneKey);
        if (!accepted)
        {
            session.FurnitureStorage.Clear();
            if (Legacy.Server.Game.Scenario.HouseEditorCancel.Releases(session, scene)) return GameProtocolResult.One(GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(character, scene))); else
            return GameProtocolResult.None;
        }

        // There is no 09:1D reply parser.
        return GameProtocolResult.One(
            GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(character, scene)));
    }

    private GameProtocolResult ProcessFurnitureTransferStart(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        _ = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var mode) ||
            !reader.TryReadInt32(out var serializedLength) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Furniture transfer-start request is invalid.");
        }

        var scene = CurrentScene(session);
        var phase = session.FurnitureStorage.PhaseName;
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryBeginUpload(
                session.CharacterId,
                session.CurrentSceneKey,
                mode,
                serializedLength);
        if (!accepted)
            session.FurnitureStorage.Clear();

        ConsoleLog.Info(
            $"Game[{session.ConnectionId}] House furniture transfer start " +
            $"(Mode: {mode}, Bytes: {serializedLength}, Scene: 0x{scene.Key:X8}, " +
            $"Pending: 0x{session.PendingSceneKey:X8}, Phase: {phase}, Accepted: {accepted}).");

        return GameProtocolResult.One(
            FurnitureStorageWireCodec.BuildTransferAcknowledgement(
                GameOpcode.DataTransferStart,
                sequence,
                accepted ? 0 : -1,
                FurnitureStorageWireCodec.TransferStartTag));
    }

    private GameProtocolResult ProcessFurnitureTransferChunk(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var mode) ||
            !reader.TryReadByte(out var chunkIndex) ||
            !reader.TryReadUInt16(out var chunkLength) ||
            reader.Remaining != chunkLength ||
            !reader.TryReadBytes(chunkLength, out var chunk))
        {
            throw new InvalidDataException("Furniture transfer-chunk request is invalid.");
        }

        var scene = CurrentScene(session);
        // testing.progression retail: an upload carries the header the editor was sent (Scenario.RetailHouse.WithRemodel).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) scene = Legacy.Server.Game.Scenario.RetailHouse.WithRemodel(scene);
        byte[]? completedUpload = null;
        var accepted = session.PendingSceneKey == 0 &&
            scene.Kind == SceneKind.House &&
            session.FurnitureStorage.TryAppendUpload(
                session.CharacterId,
                session.CurrentSceneKey,
                mode,
                chunkIndex,
                chunk,
                out completedUpload);
        if (!accepted)
        {
            session.FurnitureStorage.Clear();
            return GameProtocolResult.One(
                FurnitureStorageWireCodec.BuildTransferAcknowledgement(
                    GameOpcode.DataTransferChunk,
                    sequence,
                    -1,
                    chunkIndex));
        }
        if (completedUpload is null)
        {
            return GameProtocolResult.One(
                FurnitureStorageWireCodec.BuildTransferAcknowledgement(
                    GameOpcode.DataTransferChunk,
                    sequence,
                    0,
                    chunkIndex));
        }

        var current = HouseFurnitureFor(character, scene)
            ?? throw new InvalidDataException("Furniture upload completed outside a House scene.");
        var committed = false;
        try
        {
            committed = FurnitureStorageWireCodec.TryDecodeLayout(
                    completedUpload,
                    scene.SceneDataHeader,
                    out var decoded) &&
                TryMergeFurniturePlacement(current, decoded, out var canonical) &&
                // More pieces around one place than the client's target list holds are not saved (HouseFurnitureReach).
                HouseFurnitureReach.Saves(session, canonical) &&
                _repository.UpdateHouseFurniture(
                    session.AccountId,
                    session.CharacterId,
                    canonical) is not null;
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning(
                $"Game[{session.ConnectionId}] could not persist House furniture for " +
                $"character {session.CharacterId}: {exception.Message}");
        }
        finally
        {
            session.FurnitureStorage.Clear();
        }

        if (committed)
        {
            ConsoleLog.Success(
                $"Game[{session.ConnectionId}] saved {current.Count} House furniture row(s) " +
                $"for character {session.CharacterId}.");
        }
        var acknowledgement = FurnitureStorageWireCodec.BuildTransferAcknowledgement(
                GameOpcode.DataTransferChunk,
                sequence,
                committed ? 0 : -1,
                chunkIndex);
        if (!committed)
            return GameProtocolResult.One(acknowledgement);

        // A final transfer ACK only clears transfer bookkeeping in this client.
        var savedCharacter = RequireCharacter(session);
        return GameProtocolResult.Aggregate(
            acknowledgement,
            GameWireCodec.BuildSceneTransition(scene, HouseFurnitureFor(savedCharacter, scene)));
    }

    private static bool TryMergeFurniturePlacement(
        IReadOnlyList<HouseFurnitureItem> current,
        IReadOnlyList<HouseFurnitureItem> decoded,
        out IReadOnlyList<HouseFurnitureItem> canonical)
    {
        canonical = Array.Empty<HouseFurnitureItem>();
        if (current.Count != decoded.Count)
            return false;

        var owned = current.OrderBy(item => item.Slot).ToArray();
        var merged = new HouseFurnitureItem[owned.Length];
        for (var index = 0; index < owned.Length; index++)
        {
            var existing = owned[index].Validate();
            var edited = decoded[index].Validate();
            if (existing.Slot != edited.Slot ||
                existing.TemplateId != edited.TemplateId ||
                !FurnitureStorageWireCodec.IsLegalPlacement(edited) ||
                !existing.WirePrefix.AsSpan().SequenceEqual(edited.WirePrefix))
            {
                return false;
            }

            // House Storage rearranges an owned roster.
            merged[index] = existing with
            {
                WirePrefix = existing.WirePrefix.ToArray(),
                Orientation = edited.Orientation,
                X = edited.X,
                Y = edited.Y,
                Z = edited.Z
            };
        }
        canonical = Array.AsReadOnly(merged);
        return true;
    }

    private bool IsWardrobeTarget(
        GameSessionContext session,
        Character character,
        int target)
    {
        if (GearCloset.Portable(session, _world, target)) return true;
        var slot = target & 0x00FFFFFF;
        var scene = CurrentScene(session);
        // testing.tailorGearPreview off and testing.progression off: a placed template 3 only (ClickMenu.HouseVariants).
        if (!Legacy.Server.Configuration.ProgressionRules.Retail && !ClickMenu.HouseVariants)
            return (target & unchecked((int)0xFF000000)) == 0x01000000 &&
                   slot < byte.MaxValue &&
                   HouseFurnitureFor(character, scene)?.FirstOrDefault(item => item.Slot == slot)
                        is { TemplateId: 3, Orientation: not HouseFurnitureItem.StoredOrientation };
        // The Furniture shop can sell any native wardrobe; keep equipping gear working after a replacement.
        return (target & unchecked((int)0xFF000000)) == 0x01000000 &&
               slot < byte.MaxValue &&
               Legacy.Server.Game.Scenario.RetailHouse.IsWardrobeAt(slot, HouseFurnitureFor(character, scene));
    }

    private bool IsArmoryTarget(
        GameSessionContext session,
        Character character,
        int target)
    {
        if (GearCloset.Portable(session, _world, target)) return true;
        var slot = target & 0x00FFFFFF;
        var scene = CurrentScene(session);
        return (target & unchecked((int)0xFF000000)) == 0x01000000 &&
               slot < byte.MaxValue &&
               HouseFurnitureFor(character, scene)?.FirstOrDefault(item => item.Slot == slot)
                    is { TemplateId: 5, Orientation: not HouseFurnitureItem.StoredOrientation };
    }

    private GameProtocolResult ProcessNpcInteraction(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var entityId))
            throw new InvalidDataException("NPC interaction is truncated.");
        if (session.PendingSceneKey == 0 && session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey) && LieutenantHouse.ShowMenu())
        {
            var rows = session.Lieutenants.MenuRowsFor(entityId, session.CurrentSceneKey);
            Console.WriteLine(
                $"[trace] click {entityId:X8} -> menu rows {string.Join(", ", rows)}.");
            // Nothing may travel ahead of the menu carrying this request id.
            session.ClickMenuOpen = true;
            return GameProtocolResult.One(ClickMenu.Build(requestId, rows));
        }
        if (session.PendingSceneKey == 0 && session.Lieutenants.IsActiveInScene(entityId, session.CurrentSceneKey) &&
            session.Lieutenants.InteractionTaskFor(entityId) is { } probeTask)
        {
            var open = GameWireCodec.BuildNpcInteractionCompletion(requestId, entityId, probeTask);
            var payload = session.Lieutenants.PanelPayloadFor(entityId);
            if (payload is null)
                return GameProtocolResult.One(open);
            Console.WriteLine(
                $"[trace] click {entityId:X8} -> task {probeTask}, 10:3 payload {payload.Length} bytes.");
            return GameProtocolResult.Aggregate(
                open,
                GameWireCodec.BuildSceneTaskPanelData(requestId, (ushort)probeTask, payload));
        }
        var interaction = CurrentScene(session).NpcInteractions
            .FirstOrDefault(candidate => candidate.Target == entityId);
        if (interaction?.ClientTask is { } task)
        {
            if (task == FirstBattleWireCodec.WorkflowTaskId)
                session.FirstBattle.Issue(session.CharacterId, session.CurrentSceneKey, entityId);
            return GameProtocolResult.One(
                GameWireCodec.BuildNpcInteractionCompletion(requestId, entityId, task));
        }
        if (interaction?.Script is { } selector && !session.OutstandingClientScript.HasValue)
        {
            session.OutstandingClientScript = selector;
            var start = ClientScriptArguments.EntitySlot is { } slot
                ? ClientScriptArguments.BuildStartWithEntity(selector, slot, entityId)
                : GameWireCodec.BuildClientScriptStart(selector);
            return GameProtocolResult.Aggregate(
                GameWireCodec.BuildNpcInteractionCompletion(requestId, entityId),
                start);
        }
        return GameProtocolResult.One(
            GameWireCodec.BuildNpcInteractionCompletion(requestId, entityId));
    }

    private GameProtocolResult ProcessSceneInteraction(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var target))
            throw new InvalidDataException("Scene interaction is truncated.");
        var acknowledgement = GameWireCodec.BuildSceneInteractionCompletion(sequence, target);
        var source = CurrentScene(session);
        // Each force owns its own copy of the plazas, taverns, Market, Courtyard, Office and Guild Room.
        if (!_world.TryGetRoute(source.Id, target, out var route))
            return GameProtocolResult.One(acknowledgement);
        var visiting = session.VisitCamp is >= 1 and <= 3 && session.VisitCamp != CityForceRecords.CampOf(character.Force);
        var zone = route.To;
        if (visiting)
        {
            if (zone.StartsWith("wei-", StringComparison.Ordinal) || zone.StartsWith("shu-", StringComparison.Ordinal))
                zone = zone[4..];
            if (zone is not ("west-plaza" or "central-plaza" or "east-plaza" or "west-tavern" or "central-tavern"
                or "east-tavern" or "market" or "courtyard" or "office")) return GameProtocolResult.One(acknowledgement);
        }
        var destinationId = ForceCity.Resolve(zone, visiting ? session.VisitCamp : character.Force);
        // One tavern for the whole town: every tavern door opens it and its door leads back to the plaza one came from.
        var oneTavern = !Legacy.Server.Configuration.ProgressionRules.Retail;
        var entering = oneTavern && CityArrivals.DoorFor(destinationId) == ArrivalDoor.Tavern;
        var leaving = oneTavern && !entering && source.Id == "shu-west-tavern";
        if (entering)
        {
            if (CityArrivals.DoorFor(source.Id) is ArrivalDoor.WestPlaza or ArrivalDoor.CentralPlaza or ArrivalDoor.EastPlaza)
                session.TavernReturn = (character.Id, source.Id);
            else
                session.TavernReturn = null;
            destinationId = "shu-west-tavern";
        }
        else if (leaving)
        {
            if (target == 0x03050000)
                destinationId = session.TavernReturn is { } origin && origin.Character == character.Id
                    ? origin.Plaza : ForceCity.Resolve("west-plaza", character.Force);
            else if (target == 0x03050001 && !visiting)
                destinationId = ForceCity.Resolve("guild-room", character.Force);
        }
        if (!_world.TryGetScene(destinationId, out var destination))
            return GameProtocolResult.One(acknowledgement);
        var arrival = destinationId == route.To
            ? route.SpawnOverride ?? destination.Spawn
            : destination.Spawn;
        if (entering && CityArrivals.TryGet(destination.Key, ArrivalDoor.WestPlaza, out var inside))
            arrival = CityArrivals.SpawnOf(inside);
        if (leaving && target == 0x03050000 &&
            CityArrivals.TryGet(destination.Key, ArrivalDoor.Tavern, out var outside))
            arrival = CityArrivals.SpawnOf(outside);
        StageScene(session, destination, arrival);
        return new GameProtocolResult([
            GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(
                destination,
                HouseFurnitureFor(character, destination))),
            GameOutboundFrame.One(acknowledgement)
        ]);
    }

    private GameProtocolResult ProcessSceneLoad(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);

        CommitPendingScene(session);
        var scene = CurrentScene(session);
        // testing.progression retail: the editor's descriptor carries the new House's remodel (Scenario.RetailHouse.WithRemodel).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) scene = Legacy.Server.Game.Scenario.RetailHouse.WithRemodel(scene);
        if (scene.Kind == SceneKind.House)
        {
            return GameProtocolResult.One(
                FurnitureStorageWireCodec.BuildHouseSceneLoad(
                    sequence,
                    scene.SceneDataHeader,
                    HouseFurnitureFor(character, scene) ?? []));
        }
        return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneLoad, sequence, 0));
    }

    private GameProtocolResult ProcessSceneData(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var sceneKey))
            throw new InvalidDataException("Scene-data request is truncated.");
        var scene = _world.TryGetScene(sceneKey, out var configured) &&
                    configured.SceneDataHeader.Length == 10
            ? configured
            : _world.InitialScene;
        return GameProtocolResult.One(GameWireCodec.BuildSceneData(
            sequence,
            sceneKey,
            scene,
            scene.Kind == SceneKind.House ? HouseFurnitureFor(character, scene) : null));
    }

    private GameProtocolResult ProcessScriptCompletion(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        if (!reader.TryReadUInt32(out var requestId) ||
            !reader.TryReadInt32(out var completionResult) ||
            !reader.TryReadUInt32(out var selector))
        {
            throw new InvalidDataException("Client-script completion is truncated.");
        }
        var accepted = selector <= int.MaxValue &&
            session.OutstandingClientScript == (int)selector;
        if (accepted)
            session.OutstandingClientScript = null;
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.ClientScriptCompletion);
        writer.WriteUInt32(requestId);
        writer.WriteUInt32(accepted ? 1u : 0u);
        var response = writer.ToArray();
        // The dismissed body was kept alive for the farewell scene.
        if (accepted && session.PendingFarewellRemoval != 0)
        {
            var dismissed = session.PendingFarewellRemoval;
            session.PendingFarewellRemoval = 0;
            Console.WriteLine($"[trace] farewell scene ended; removing 0x{dismissed:X8}.");
            return GameProtocolResult.Aggregate(
                response,
                GameWireCodec.BuildEntityRemoval(dismissed),
                LieutenantRosterCodec.Build(0, session.Lieutenants));
        }
        if (!accepted || selector != FirstBattleWireCodec.DialogueSelector)
            return GameProtocolResult.One(response);
        if (completionResult != 0)
        {
            session.FirstBattle.CancelDialogue();
            return GameProtocolResult.One(response);
        }
        if (!session.FirstBattle.TryCompleteDialogue(
                session.CharacterId,
                session.CurrentSceneKey) ||
            !_world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) ||
            preparation.Kind != SceneKind.QuestRoom)
        {
            return GameProtocolResult.One(response);
        }
        StageScene(session, preparation, preparation.Spawn);
        return new GameProtocolResult([
            GameOutboundFrame.One(response),
            GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(preparation))
        ]);
    }

    private GameProtocolResult ProcessTutorialBattleList(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var requestId = ReadSequence(ref reader);
        ushort workflow = FirstBattleWireCodec.WorkflowTaskId;
        byte mode = FirstBattleWireCodec.InteractionMode;
        int target;
        if (reader.Remaining == sizeof(int))
        {
            if (!reader.TryReadInt32(out target))
                throw new InvalidDataException("Legacy task-69 list request is truncated.");
        }
        else if (!reader.TryReadUInt16(out workflow) ||
                 !reader.TryReadByte(out mode) ||
                 !reader.TryReadInt32(out target))
        {
            throw new InvalidDataException("Task-69 list request is truncated.");
        }
        if (workflow != FirstBattleWireCodec.WorkflowTaskId ||
            mode != FirstBattleWireCodec.InteractionMode ||
            target != FirstBattleWireCodec.InstructorEntityId ||
            !session.FirstBattle.TryOffer(
                session.CharacterId,
                session.CurrentSceneKey,
                target))
        {
            return GameProtocolResult.None;
        }
        return GameProtocolResult.One(FirstBattleWireCodec.BuildTaskList(requestId));
    }

    private GameProtocolResult ProcessTutorialBattleAccept(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var workflow) ||
            !reader.TryReadByte(out var mode) ||
            !reader.TryReadInt32(out var target) ||
            !reader.TryReadUInt16(out var configurationLength) ||
            !reader.TryReadBytes(configurationLength, out var configuration))
        {
            throw new InvalidDataException("Task-69 acceptance is truncated.");
        }
        if (workflow != FirstBattleWireCodec.WorkflowTaskId ||
            mode != FirstBattleWireCodec.InteractionMode ||
            target != FirstBattleWireCodec.InstructorEntityId ||
            !FirstBattleWireCodec.IsAcceptedConfiguration(configuration) ||
            !session.FirstBattle.TryAccept(
                session.CharacterId,
                session.CurrentSceneKey,
                target,
                out var handle))
        {
            return GameProtocolResult.None;
        }
        if (_repository.EnsureCharacterHasWeapon(
                session.AccountId,
                session.CharacterId,
                FirstBattleWireCodec.StarterWeaponCatalogId,
                CharacterDefaults.FirstBattleStarterWeaponCatalogRank) is null)
        {
            throw new InvalidDataException("Task 573 could not grant its starter weapon.");
        }
        return GameProtocolResult.One(FirstBattleWireCodec.BuildAccept(requestId, handle));
    }

    private static GameProtocolResult ProcessTutorialBattleFinalize(
        GameSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var requestId = ReadSequence(ref reader);
        if (!reader.TryReadUInt16(out var workflow) ||
            !reader.TryReadByte(out var mode) ||
            !reader.TryReadInt32(out var target) ||
            !reader.TryReadInt32(out var handle) ||
            !reader.TryReadByte(out var finalValue))
        {
            throw new InvalidDataException("Task-69 finalization is truncated.");
        }
        var hasMarker = reader.Remaining == 1;
        if (hasMarker && (!reader.TryReadByte(out var marker) ||
            marker != FirstBattleWireCodec.OptionalFinalizeMarker))
        {
            return GameProtocolResult.None;
        }
        if (workflow != FirstBattleWireCodec.WorkflowTaskId ||
            mode != FirstBattleWireCodec.InteractionMode ||
            target != FirstBattleWireCodec.InstructorEntityId ||
            finalValue != 0 || session.OutstandingClientScript.HasValue ||
            !session.FirstBattle.TryFinalize(
                session.CharacterId,
                session.CurrentSceneKey,
                target,
                handle))
        {
            return GameProtocolResult.None;
        }
        session.StartedClientScripts.Add(FirstBattleWireCodec.DialogueSelector);
        session.OutstandingClientScript = FirstBattleWireCodec.DialogueSelector;
        return new GameProtocolResult([
            GameOutboundFrame.One(FirstBattleWireCodec.BuildFinalize(requestId)),
            GameOutboundFrame.One(
                GameWireCodec.BuildClientScriptStart(FirstBattleWireCodec.DialogueSelector))
        ]);
    }

    private GameProtocolResult ProcessQuestRoom(
        GameSessionContext session, GameOpcode opcode, ref NetworkPacketReader reader)
    {
        if (opcode == GameOpcode.QuestRoomReady && CampaignRoomProtocol.Admits(session, session.CurrentSceneKey) &&
            session.PendingSceneKey == 0)
            return ProcessCampaignRoomReady(session, ref reader);
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        var inRoom = session.CurrentSceneKey == FirstBattleWireCodec.PreparationSceneKey &&
                     session.PendingSceneKey == 0;
        if (opcode == GameOpcode.QuestRoomClose)
        {
            if (!reader.TryReadByte(out var reason) || reason != 0 || reader.Remaining != 0)
                throw new InvalidDataException("QUEST close request is malformed.");
            if (!inRoom || session.FirstBattle.Phase != FirstBattlePhase.Leaving ||
                !_world.TryGetScene(session.FirstBattle.SourceSceneKey, out var source))
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
            session.FirstBattle.Reset();
            StageScene(session, source, source.Spawn);
            return GameProtocolResult.Aggregate(
                FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence),
                GameWireCodec.BuildSceneTransition(source));
        }
        if (!reader.TryReadInt32(out var handle))
            throw new InvalidDataException("QUEST request is missing its room handle.");
        if (opcode == GameOpcode.QuestRoomLeave)
        {
            if (!reader.TryReadInt32(out var characterId) || !reader.TryReadByte(out var marker) ||
                !reader.TryReadByte(out _) || marker != 0 || reader.Remaining != 0)
                throw new InvalidDataException("QUEST leave request is malformed.");
            var generation = session.FirstBattle.Generation;
            // testing.progression retail: a Leave read after the launch frame went out is refused; the client is connecting to the Battle
            // port (FirstBattleSessionState.LaunchWritten).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && session.FirstBattle.LaunchWritten) return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
            if (!inRoom || characterId != character.Id || !session.FirstBattle.TryLeaveQuest(character.Id, handle))
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
            _battleHandoffs.TryRevoke(character.Id, generation);
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence));
        }
        if (opcode == GameOpcode.QuestRoomReady)
        {
            if (!reader.TryReadByte(out var selector) || selector > 1 || reader.Remaining != 0)
                throw new InvalidDataException("QUEST readiness request is malformed.");
            if (!inRoom || !session.FirstBattle.MatchesQuestRoom(character.Id, handle))
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false, -1));
            var generation = session.FirstBattle.Generation;
            if (selector == 1)
            {
                // testing.progression retail: a Withdraw read after the launch frame went out is refused; the client is connecting to the
                // Battle port (FirstBattleSessionState.LaunchWritten).
                if (Legacy.Server.Configuration.ProgressionRules.Retail && session.FirstBattle.LaunchWritten) return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false, -1));
                if (session.FirstBattle.Phase == FirstBattlePhase.LoadoutDescribed)
                    return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false));
                if (!session.FirstBattle.TryWithdrawQuestReady(character.Id, handle))
                    return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false, -1));
                _battleHandoffs.TryRevoke(character.Id, generation);
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false));
            }
            if (session.FirstBattle.Phase == FirstBattlePhase.LaunchScheduled)
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true,
                    timer: session.FirstBattle.RemainingReadyTimer));
            if (session.LoginToken.Length != LoginTicketRegistry.TokenLength ||
                !session.FirstBattle.TryQuestReady(character.Id, handle, out var launch))
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false, -1));
            var admission = new BattleAdmission(session.AccountId, character.Id, handle, session.ConnectionId, generation);
            if (!_battleHandoffs.TryArm(admission, session.LoginToken, session.RemoteAddress,
                    TimeSpan.FromSeconds(FirstBattleWireCodec.HandoffLifetimeSeconds)) ||
                !session.FirstBattle.TrySchedule(launch))
            {
                _battleHandoffs.TryRevoke(character.Id, generation);
                session.FirstBattle.TryWithdrawQuestReady(character.Id, handle);
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, false, -1));
            }
            return new GameProtocolResult([
                GameOutboundFrame.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true)),
                GameOutboundFrame.Delayed(TimeSpan.FromSeconds(FirstBattleWireCodec.LaunchDelaySeconds),
                    FirstBattleLobbyCodec.BuildEndpoint(_battlePresentation), FirstBattleLobbyCodec.BuildStart())
                with
                {
                    CanSend = () => session.FirstBattle.IsLaunchCurrent(launch),
                    // testing.progression retail: the written launch frame marks the launch (FirstBattleSessionState.LaunchWritten).
                    AfterWrite = Legacy.Server.Configuration.ProgressionRules.Retail ? () => session.FirstBattle.MarkLaunchWritten(launch) : null,
                    Cancellation = session.FirstBattle.LaunchCancellation
                }
            ]);
        }
        if (reader.Remaining != 0)
            throw new InvalidDataException("QUEST descriptor/loadout request has trailing data.");
        if (!inRoom || !session.FirstBattle.MatchesQuestRoom(character.Id, handle))
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
        if (opcode == GameOpcode.QuestRoomDescriptor)
        {
            if (!session.FirstBattle.TryDescribePreparation(character.Id))
                return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
            ConsoleLog.Info($"Game[{session.ConnectionId}] opening task-573 QUEST room {handle} (1 player, 7 closed slots, 03:00).");
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildDescriptor(sequence, handle, character));
        }
        if (!session.FirstBattle.TryQuestLoadout(character.Id, handle))
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildAcknowledgement(opcode, sequence, -1));
        return GameProtocolResult.One(FirstBattleLobbyCodec.BuildLoadout(sequence, handle, character));
    }

    /// <summary>080A of a Campaign front's room (app 9, mode 5).</summary>
    private GameProtocolResult ProcessCampaignRoomReady(GameSessionContext session, ref NetworkPacketReader reader)
    {
        var character = RequireCharacter(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var handle) || !reader.TryReadByte(out var selector) || selector > 1 ||
            reader.Remaining != 0)
            throw new InvalidDataException("Campaign room readiness request is malformed.");
        if (!CampaignRoomProtocol.TryGet(session, out var room) || room.Handle != handle || room.Plan is not { } plan)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {handle} ready {selector}: no battle plan; not ready.");
            return GameProtocolResult.One(CampaignRoomWireCodec.BuildNotReady(sequence, handle, -1));
        }
        if (selector == 1)
        {
            if (room.Phase == CampaignRoomProtocol.Phase.LaunchScheduled)
            {
                var armed = new BattleAdmission(session.AccountId, character.Id, handle, session.ConnectionId, room.Generation);
                _battleHandoffs.TryRevoke(character.Id, room.Generation);
                CampaignBattleRegistry.Remove(armed);
                CampaignRoomProtocol.CancelLaunch(room);
            }
            return GameProtocolResult.One(CampaignRoomWireCodec.BuildNotReady(sequence, handle, 0));
        }
        if (room.Phase == CampaignRoomProtocol.Phase.LaunchScheduled)
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true));
        if (room.Phase != CampaignRoomProtocol.Phase.Described ||
            session.LoginToken.Length != LoginTicketRegistry.TokenLength)
            return GameProtocolResult.One(CampaignRoomWireCodec.BuildNotReady(sequence, handle, -1));
        if (Battle.Split.PveLaunch.TryCampaign(session, character, room, plan, sequence, handle, _repository, out var remoteCampaign)) return remoteCampaign;
        var generation = CampaignRoomProtocol.BeginLaunch(room);
        var admission = new BattleAdmission(session.AccountId, character.Id, handle, session.ConnectionId, generation);
        if (!_battleHandoffs.TryArm(admission, session.LoginToken, session.RemoteAddress,
                TimeSpan.FromSeconds(FirstBattleWireCodec.HandoffLifetimeSeconds)))
        {
            CampaignRoomProtocol.CancelLaunch(room);
            return GameProtocolResult.One(CampaignRoomWireCodec.BuildNotReady(sequence, handle, -1));
        }
        if (CampaignGearResist.On) CampaignGearResist.Attach(plan, CampaignGearResist.Freeze(character, _repository));
        CampaignBattleRegistry.Register(admission, plan);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {handle} ready: battle of Campaign {plan.Campaign} armed " +
            $"(map {plan.Map}, variant {plan.Variant}, Force {plan.OwnForce} vs {plan.EnemyForce}); 6C01/6D01 in " +
            $"{FirstBattleWireCodec.LaunchDelaySeconds} s.");
        return new GameProtocolResult([
            GameOutboundFrame.One(FirstBattleLobbyCodec.BuildReady(sequence, handle, true)),
            GameOutboundFrame.Delayed(TimeSpan.FromSeconds(FirstBattleWireCodec.LaunchDelaySeconds),
                FirstBattleLobbyCodec.BuildEndpoint(_battlePresentation), FirstBattleLobbyCodec.BuildStart())
            with
            {
                CanSend = () => CampaignRoomProtocol.IsLaunchCurrent(session, room, generation)
            }
        ]);
    }

    private Scene CurrentScene(GameSessionContext session)
        => _world.TryGetScene(session.CurrentSceneKey, out var scene)
            ? scene
            : throw new InvalidDataException("Game session has no configured active scene.");

    private Scene RequiredScene(string id)
        => _world.TryGetScene(id, out var scene)
            ? scene
            : throw new InvalidDataException($"Required scene '{id}' is not configured.");

    private Character RequireCharacter(GameSessionContext session)
    {
        RequireAuthenticated(session);
        return _repository.GetCharacter(session.AccountId, session.CharacterId)
            ?? throw new InvalidDataException("Authenticated character no longer exists.");
    }

    private static IReadOnlyList<HouseFurnitureItem>? HouseFurnitureFor(
        Character character,
        Scene scene)
    {
        if (scene.Kind != SceneKind.House)
            return null;
        if (character.HouseFurniture is not null)
            return character.HouseFurniture;

        // Missing persisted furniture is a legacy/new-character marker.
        return scene.Objects
            .OrderBy(item => item.Slot)
            .Select(item => new HouseFurnitureItem(
                item.Slot,
                new byte[HouseFurnitureItem.WirePrefixLength],
                item.Orientation,
                item.TemplateId,
                item.X,
                item.Y,
                item.Z))
            .ToArray();
    }

    /// <summary>The House rows of <paramref name="character"/> as its own 680B carries them; null for a scene that is no House.</summary>
    internal static IReadOnlyList<HouseFurnitureItem>? HouseFurnitureOf(Character character, Scene scene) => HouseFurnitureFor(character, scene);

    private static void ApplyScene(GameSessionContext session, Scene scene, SceneSpawn spawn)
    {
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.CurrentSceneKey = scene.Key;
        session.MountForbidden = scene.Kind is SceneKind.House or SceneKind.BattlePreparation or SceneKind.NativeBattleRoom
            or SceneKind.NativeBattleResults or SceneKind.QuestRoom || CityArrivals.DoorFor(scene.Id) == ArrivalDoor.Tavern;
        session.RemountOnSync = !session.MountForbidden && (session.Mounted || session.RemountOnSync);
        session.Riding.ClearBody();
        session.PendingSceneKey = 0;
        session.PendingSpawn = null;
        session.Spawn = spawn;
        session.LastPosition = spawn;
        session.StartedClientScripts.Clear();
        session.OutstandingClientScript = null;
        session.Wardrobe.Clear();
        session.Armory.Clear();
        session.FurnitureStorage.Clear();
        session.GardenShed.Clear();
    }

    private static void StageScene(GameSessionContext session, Scene scene, SceneSpawn spawn)
    {
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = scene.Key;
        session.PendingSpawn = spawn;
    }

    private void CommitPendingScene(GameSessionContext session)
    {
        if (session.PendingSceneKey == 0)
            return;
        if (!_world.TryGetScene(session.PendingSceneKey, out var scene))
            throw new InvalidDataException("Pending scene is not configured.");
        ApplyScene(session, scene, session.PendingSpawn ?? scene.Spawn);
    }

    private static bool TryReadPosition(
        ref NetworkPacketReader reader,
        out SceneSpawn position)
    {
        position = default!;
        if (!reader.TryReadInt16(out var x) ||
            !reader.TryReadInt16(out var z) ||
            !reader.TryReadByte(out var height) ||
            !reader.TryReadByte(out var heading))
        {
            return false;
        }
        position = new SceneSpawn(x, z, height, heading);
        return true;
    }

    private static int ReadSequence(ref NetworkPacketReader reader)
        => reader.TryReadInt32(out var sequence)
            ? sequence
            : throw new InvalidDataException("Game packet has no sequence number.");

    private static void RequireAuthenticated(GameSessionContext session)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0)
            throw new InvalidDataException("Game operation requires an authenticated character.");
    }
}
