using Legacy.Server.Game;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.Domain;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed class BattleProtocolProcessor
{
    private const int MaximumProtocolReportLength = 4096;
    private readonly IGameRepository _repository;
    private readonly BattleHandoffRegistry _handoffs;
    private readonly GameConnectionRegistry _gameConnections;
    private readonly ClientWeaponCatalog _weapons;
    private readonly GameReturnRegistry _gameReturns;
    private readonly string? _tutorialFlowClientSha256;

    public BattleProtocolProcessor(
        IGameRepository repository,
        BattleHandoffRegistry handoffs,
        GameConnectionRegistry gameConnections,
        ClientWeaponCatalog weapons)
        : this(
            repository,
            handoffs,
            gameConnections,
            weapons,
            new GameReturnRegistry())
    {
    }

    public BattleProtocolProcessor(
        IGameRepository repository,
        BattleHandoffRegistry handoffs,
        GameConnectionRegistry gameConnections,
        ClientWeaponCatalog weapons,
        GameReturnRegistry gameReturns,
        string? tutorialFlowClientSha256 = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _handoffs = handoffs ?? throw new ArgumentNullException(nameof(handoffs));
        _gameConnections = gameConnections ??
            throw new ArgumentNullException(nameof(gameConnections));
        _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
        _gameReturns = gameReturns ?? throw new ArgumentNullException(nameof(gameReturns));
        _tutorialFlowClientSha256 = tutorialFlowClientSha256;
    }

    public BattleProtocolResult Process(
        BattleSessionContext session,
        ReadOnlySpan<byte> packet)
    {
        if (Transport.PacketBudget.Active && Transport.PacketBudget.DropsBattle(session, packet)) return BattleProtocolResult.None; else
        if (Transport.PacketFaults.Active && Transport.PacketFaults.TryBattle(this, session, packet, out var contained)) return contained;
        ArgumentNullException.ThrowIfNull(session);
        if (ArenaBattleProtocol.TryProcess(session, packet, _repository, _weapons, _gameReturns, out var arena))
            return arena;
        // The deadline wins over an incoming hit at or after expiry.
        var timeout = ProcessTimeout(session);
        if (timeout.Packets.Count != 0)
            return timeout;
        if (!packet.IsEmpty && packet[0] == 0x65)
            return ProcessWorldEvent(session, packet);
        var reader = new NetworkPacketReader(packet);
        if (!reader.TryReadUInt16(out var rawOpcode))
            throw new InvalidDataException("Battle packet has no opcode.");
        var result = (BattleOpcode)rawOpcode switch
        {
            BattleOpcode.ConnectionProbe => ProcessConnectionProbe(session, ref reader),
            BattleOpcode.PostAuthenticationReady => ProcessPostAuthenticationReady(
                session, ref reader),
            BattleOpcode.Bootstrap => ProcessBootstrap(session, ref reader),
            BattleOpcode.ResourceBatch => ProcessResourceBatch(session, ref reader),
            // testing.loadingRows ready: this player's row on the loading screens of the others, 64:05 (LoadingRows.cs).
            BattleOpcode.ResourceCommit when LoadingRows.On => LoadingRows.AfterCommit(ProcessResourceCommit(session, ref reader), session, reader.Remaining == 0),
            BattleOpcode.ResourceCommit => ProcessResourceCommit(session, ref reader),
            BattleOpcode.StageInitialization => ProcessStageInitialization(session, ref reader),
            BattleOpcode.StageInitializationComplete =>
                ProcessStageInitializationComplete(session, ref reader),
            BattleOpcode.ClientProtocolReport => ProcessProtocolReport(session, ref reader),
            _ => throw new InvalidDataException($"Unsupported Battle opcode 0x{rawOpcode:X4}.")
        };
        if (reader.Remaining != 0)
            throw new InvalidDataException($"Battle opcode 0x{rawOpcode:X4} has trailing data.");
        return result;
    }

    private BattleProtocolResult ProcessConnectionProbe(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var characterId) ||
            !reader.TryReadUInt16(out var tokenLength) ||
            tokenLength != LoginTicketRegistry.TokenLength ||
            reader.Remaining != tokenLength ||
            !reader.TryReadBytes(tokenLength, out var token))
        {
            throw new InvalidDataException("Battle authentication request is malformed.");
        }
        if (BattleAdmissionPolicy.Lease) return BattleAdmissionPolicy.TryAdmit(_handoffs, _gameConnections, session, characterId, token, sequence) ? BattleProtocolResult.One(BuildResult(BattleOpcode.ConnectionProbe, sequence)) : BattleProtocolResult.None; else
        if (!_handoffs.TryConsume(
                characterId,
                token,
                session.RemoteAddress,
                out var admission) ||
            admission.CharacterId != characterId ||
            !_repository.IsCharacterOwnedBy(admission.AccountId, admission.CharacterId) ||
            !_gameConnections.IsCurrent(admission) ||
            !session.TryAuthenticate(admission, token, sequence))
        {
            return BattleProtocolResult.None;
        }
        return BattleProtocolResult.One(BuildResult(BattleOpcode.ConnectionProbe, sequence));
    }

    private static BattleProtocolResult ProcessPostAuthenticationReady(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!session.TryAdvance(
                BattleSessionPhase.Authenticated,
                BattleSessionPhase.Ready,
                sequence))
        {
            return BattleProtocolResult.None;
        }
        if (BattleAiSeeds.On) return BattleProtocolResult.One(BattleAiSeeds.PostAuthenticationReady(sequence)); else
        return BattleProtocolResult.One(
            BuildResult(BattleOpcode.PostAuthenticationReady, sequence));
    }

    private BattleProtocolResult ProcessBootstrap(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (session.Admission is not { } admission ||
            !session.TryAdvance(
                BattleSessionPhase.Ready,
                BattleSessionPhase.Bootstrapped,
                sequence))
        {
            return BattleProtocolResult.None;
        }
        var character = _repository.GetCharacter(admission.AccountId, admission.CharacterId)
            ?? throw new InvalidDataException("Battle character no longer exists.");
        var weaponId = character.WeaponId == 0
            ? CharacterDefaults.FirstBattleStarterWeaponCatalogId
            : character.WeaponId;
        var weapon = _weapons.GetRequired(weaponId);
        if (character.WeaponId == 0)
        {
            character = _repository.EnsureCharacterHasWeapon(
                    admission.AccountId,
                    admission.CharacterId,
                    weaponId,
                    weapon.Rank)
                ?? throw new InvalidDataException("Battle starter weapon could not be persisted.");
        }
        if (CampaignBattleRegistry.TryGet(admission, out var campaign))
        {
            session.ConfigureCampaign(campaign);
            session.CampaignRuntime?.UseWeapon(weapon.CatalogId);
            session.CampaignMusou = BattleMusouCatalog.ForWeapon(weapon.CatalogId, character.Gender);
            ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign Musou maximum: {session.CampaignMusou?.Maximum ?? 0}; " +
                $"gain: {BattleMusouGauge.HitGain} per accepted hit; missing profile disables gain.");
            ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign {campaign.Campaign} battle: mode 5, map {campaign.Map}, " +
                $"variant {campaign.Variant}, Force {campaign.OwnForce} vs {campaign.EnemyForce}, player object " +
                $"{campaign.Player.ObjectId} at {campaign.Player.X}/{campaign.Player.Z}, weapon {weapon.CatalogId} " +
                $"(flask ring layout {CampaignFlaskRing.LayoutOf(weapon.CatalogId)}).");
            // testing.progression retail: the sides of the Campaign battle's hits from the bootstrap the client gets
            // (Scenario/CampaignRetailDamage.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is { } retailCampaign) return Scenario.CampaignRetailDamage.Bootstrap(session, retailCampaign, CampaignBattleCodec.BuildBootstrap(sequence, character, weapon, campaign), character, weapon.CatalogId, _repository, admission);
            // testing.campaignDamage retail: the same bytes, only read for the sides of the hits
            // (Scenario/CampaignRetailDamage.TestPeriod.cs).
            if (CampaignDamage.On && session.CampaignRuntime is { } stats)
            {
                var campaignBootstrap = CampaignBattleCodec.BuildBootstrap(sequence, character, weapon, campaign);
                Scenario.CampaignRetailDamage.UseSides(stats, campaignBootstrap, character, weapon.CatalogId, session.ConnectionId);
                return BattleProtocolResult.Bootstrap(campaignBootstrap, admission);
            }
            return BattleProtocolResult.Bootstrap(
                CampaignBattleCodec.BuildBootstrap(sequence, character, weapon, campaign), admission);
        }
        // testing.progression retail: the battle of a quest room's task, armed on its Confirm (Battle.Scenario.QuestBattle).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryBootstrap(session, sequence, character, weapon, admission, session.Clock, _repository, out var questBootstrap)) return questBootstrap;
        var bootstrap = TutorialBattleBootstrapCodec.Build(sequence, character, weapon);
        // testing.progression retail: the worn copy's emblems and temper record in the First Battle's 02:06
        // (Scenario/WeaponCopyBootstrap.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) ConsoleLog.Info(Scenario.WeaponCopyBootstrap.Apply(bootstrap, Scenario.WeaponCopyBootstrap.EquippedCopy(character), $"Battle[{session.ConnectionId}]"));
        // testing.progression retail: NPC row 0's task-local name in the First Battle's 02:06, world pair 1 (Scenario/LeaderNamePair.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) ConsoleLog.Info(Scenario.LeaderNamePair.Apply(bootstrap, $"Battle[{session.ConnectionId}]"));
        if (_tutorialFlowClientSha256 is not null)
        {
            session.ConfigureMissionPreview(_tutorialFlowClientSha256, character);
            // testing.progression retail: the sides of the First Battle's hits from the bootstrap the client gets
            // (TutorialMissionRuntime.RetailDamage.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) session.Mission?.UseRetailDamage(TutorialRetailDamage.For(bootstrap, character, _repository, admission.AccountId, admission.CharacterId), session.ConnectionId);
            // testing.progression retail: the attempt's Musou gauge, empty at the start (TutorialMissionRuntime.PveMusou.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) session.Mission?.UsePveMusou(PveMusou.For(weapon.CatalogId, character.Gender), session.ConnectionId);
            // testing.progression retail: the special item of the player's record (wire 20) and its effects, Aged Wine's full gauge
            // (TutorialMissionRuntime.ItemEffects.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) { session.Mission?.UseRetailItems(bootstrap, session.ConnectionId); session.Mission?.StartRetailItemsMusou(); }
            ConsoleLog.Warning($"Battle[{session.ConnectionId}] the first battle's lessons run with 6/9/9/9 encounters; nothing of them is kept.");
        }
        return BattleProtocolResult.Bootstrap(bootstrap, admission);
    }

    private static BattleProtocolResult ProcessResourceBatch(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var marker) || marker != 0)
            throw new InvalidDataException("Battle resource batch has an invalid marker.");
        _ = session.TryAcceptResourceBatch(sequence);
        return BattleProtocolResult.None;
    }

    private static BattleProtocolResult ProcessResourceCommit(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!session.TryAdvance(
                BattleSessionPhase.Bootstrapped,
                BattleSessionPhase.ResourcesCommitted,
                sequence))
        {
            return BattleProtocolResult.None;
        }
        if (BattleAiSeeds.On) return BattleProtocolResult.Aggregate(BattleAiSeeds.ResourceCommitResult(sequence), BuildBodyless(BattleOpcode.ResourceActivation)); else
        return BattleProtocolResult.Aggregate(
            BuildResult(BattleOpcode.ResourceCommitResult, sequence),
            BuildBodyless(BattleOpcode.ResourceActivation));
    }

    private static BattleProtocolResult ProcessStageInitialization(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!session.TryAdvance(
                BattleSessionPhase.ResourcesCommitted,
                BattleSessionPhase.StagePresented,
                sequence))
        {
            return BattleProtocolResult.None;
        }
        if (!session.TryInitializeTutorialState())
            throw new InvalidOperationException("Tutorial actor state could not be initialized.");
        if (session.Campaign is not null)
            return BattleProtocolResult.Many(CampaignBattleCodec.BuildOpening());
        // testing.progression retail: a quest battle's opening handshake (Battle.Scenario.QuestMissionRuntime).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(session, out var questStage)) return BattleProtocolResult.Many(questStage.BuildStartup());
        return BattleProtocolResult.Many(session.Mission?.BuildStartup(sequence) ?? TutorialStageCodec.BuildStartup(sequence));
    }

    private static BattleProtocolResult ProcessStageInitializationComplete(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!session.TryAdvance(
            BattleSessionPhase.StagePresented,
            BattleSessionPhase.Active,
            sequence))
        {
            return BattleProtocolResult.None;
        }
        // Do not respawn on a repeated completion acknowledgement.
        if (session.Campaign is { } campaign && session.CampaignRuntime is { } opening)
        {
            var population = opening.BuildPopulation(sequence).ToList();
            // testing.progression retail: the player's event 32 is in this answer, the special item's periods start
            // (Scenario/CampaignRetailEffects.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) Scenario.CampaignRetailEffects.Bind(opening);
            ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign opening finished: the player spawns with " +
                $"{opening.ActiveGroups} of {campaign.Sources.Count} NPC groups near it ({opening.ActiveRoles} roles), " +
                $"{campaign.Bases.Count} bases, then event 43.");
            return BattleProtocolResult.Many(population);
        }
        // testing.progression retail: a quest battle's player, its phase 0 and its first texts (Battle.Scenario.QuestMissionRuntime).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(session, out var questReady)) return Scenario.QuestBattle.Ready(session, questReady, sequence);
        var packets = session.Mission?.BuildPlayerReady(sequence).ToList() ?? [];
        // testing.progression retail: the player's event 32 is in this answer, event 38 may follow from now
        // (TutorialMissionRuntime.PveMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) session.Mission?.BindPveMusou();
        // testing.progression retail: the special item's periods start with the player's event 32 (TutorialMissionRuntime.ItemEffects.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) session.Mission?.BindRetailItems();
        packets.AddRange(session.PollMission(sequence));
        return BattleProtocolResult.Many(packets);
    }

    private BattleProtocolResult ProcessWorldEvent(
        BattleSessionContext session,
        ReadOnlySpan<byte> packet)
    {
        if (!ClientWorldEventCodec.TryReadEnvelope(
                packet,
                out var sequence,
                out var tick,
                out var payload) ||
            !ClientWorldEventCodec.TryReadOrderedEvents(payload, out var observations) ||
            !session.TryAcceptWorldEvent(sequence, tick, out var acknowledge))
        {
            return BattleProtocolResult.None;
        }
        // testing.battleTell live: a battle of one player's first report and what it wrote to itself (Game.BattleTell.Seats.cs).
        if (BattleTell.Live) BattleTell.HeardAlone(session, payload, _repository);
        // testing.progression retail: a quest battle's world events (Battle.Scenario.QuestBattle).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(session, out var questWorld)) return Scenario.QuestBattle.World(session, questWorld, sequence, observations, payload, acknowledge, _gameReturns, _repository);
        var responses = new List<byte[]>();
        var batchRevision = session.Mission?.Revision ?? 0;
        foreach (var observation in observations)
        {
            if (observation.Kind == ClientWorldObservationKind.MusouRequest)
            {
                // testing.progression retail: the First Battle answers the Musou request itself, event 64 after a recovery
                // (TutorialMissionRuntime.RetailMusou.cs).
                if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is null && session.Mission is { } musouMission) { musouMission.AnswerRetailMusouRequest(unchecked((int)sequence), responses); continue; }
                var approved = CampaignMusouActivation.TryApprove(session.CampaignRuntime,
                    session.CampaignMusou, unchecked((int)sequence), responses);
                if (session.CampaignRuntime is not null)
                    ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign Musou request 28: " +
                        $"Approved: {approved}; Gauge: {session.CampaignMusou?.Value}/{session.CampaignMusou?.Maximum}; " +
                        $"Active: {session.CampaignMusou?.Active}.");
                continue;
            }
            if (observation.Kind == ClientWorldObservationKind.Action)
            {
                var action = observation.Action;
                // testing.progression retail: the First Battle's gauge mirrors the client's Musou spending
                // (TutorialMissionRuntime.PveMusou.cs).
                if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is null) session.Mission?.PveMusouObserveAction(action, unchecked((int)sequence), responses);
                if (session.CampaignMusou is { } spending && spending.ObserveAction(action))
                {
                    responses.Add(BattleMusouGauge.BuildUpdate(unchecked((int)sequence), 0, spending.Value));
                    ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign Musou spend ended: " +
                        $"{spending.Value}/{spending.Maximum} (Motion: {action.Motion}, Tick: {tick}).");
                }
                session.CampaignRuntime?.ObserveMotion(action.Role, action.X, action.Z);
                session.ObserveMissionAction(batchRevision, action);
                if (session.TryObserveLocalMotion(action))
                    ConsoleLog.Info($"Battle[{session.ConnectionId}] tutorial action observation " +
                        $"(Event: {action.EventId}, Motion: {action.Motion}, Previous: {action.PreviousMotion}, " +
                        $"Flags: {action.Flags}, Phase: {action.MotionPhase}, Value: {action.ActionValue}, " +
                        $"PreviousPhase: {action.PreviousMotionPhase}, Sequence: {sequence}, Tick: {tick}, " +
                        $"ElapsedMs: {(long)(session.TutorialElapsedTime?.TotalMilliseconds ?? 0)}).");
                if (session.TryTraceNpcMotion(action))
                    ConsoleLog.Info($"Battle[{session.ConnectionId}] npc motion (Role: {action.Role}, " +
                        $"Motion: {action.Motion}, X: {action.X}, Z: {action.Z}, " +
                        $"ElapsedMs: {(long)(session.TutorialElapsedTime?.TotalMilliseconds ?? 0)}).");
                continue;
            }
            if (observation.Kind == ClientWorldObservationKind.ItemPickup && session.CampaignRuntime is { } pickupRuntime)
            {
                var pickup = observation.ItemPickup;
                var kind = pickupRuntime.ItemIn(pickup.Slot);
                var picked = pickupRuntime.TryPickup(pickup.Role, pickup.Slot, pickup.X, pickup.Z,
                    unchecked((int)sequence), responses);
                ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign item pickup (Role: {pickup.Role}, Slot: " +
                    $"{pickup.Slot}, Kind: {kind}, Accepted: {picked}, Flasks: {pickupRuntime.Flasks}, Life: " +
                    $"{pickupRuntime.HealthOf(0)}).");
                continue;
            }
            if (observation.Kind == ClientWorldObservationKind.FlaskUpgrade && session.CampaignRuntime is { } upgradeRuntime)
            {
                var held = upgradeRuntime.Flasks;
                var type = upgradeRuntime.TryFlaskUpgrade(unchecked((int)sequence), responses);
                ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign flask upgrade (Flasks: {held}, Type: {type}, " +
                    $"Upgrades: {upgradeRuntime.FlaskUpgrades}).");
                continue;
            }
            if (observation.Kind != ClientWorldObservationKind.Combat)
                continue;
            var combatEvent = observation.Combat;
            if (session.CampaignRuntime is { } campaignRuntime)
            {
                // testing.progression retail, testing.campaignDamage retail: the reported move of the hit, for the formula
                // (Scenario/CampaignRetailDamage.cs).
                if (Legacy.Server.Configuration.ProgressionRules.Retail || CampaignDamage.On) Scenario.CampaignRetailDamage.Note(campaignRuntime, observation.HitDetail);
                var campaignApplied = campaignRuntime.TryHit(combatEvent.AttackerRole, combatEvent.TargetRole,
                    unchecked((int)sequence), responses, out var campaignKnockout);
                if (campaignApplied && session.CampaignMusou is { } musou && musou.GainForAcceptedHit(combatEvent.AttackerRole))
                {
                    responses.Add(BattleMusouGauge.BuildUpdate(unchecked((int)sequence), 0, musou.Value));
                    if (musou.Value == musou.Maximum || campaignRuntime.AppliedHits <= 20)
                        ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign Musou gain: {musou.Value}/{musou.Maximum}.");
                }
                if (campaignKnockout || campaignRuntime.ReportTrace())
                    ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign hit (Event: {combatEvent.EventId}, Attacker: " +
                        $"{combatEvent.AttackerRole}, Target: {combatEvent.TargetRole}, Applied: {campaignApplied}, Remaining: " +
                        $"{campaignRuntime.HealthOf(combatEvent.TargetRole)}{(campaignKnockout ? ", defeated" : "")}, " +
                        $"K.O.s: {campaignRuntime.KnockoutCount}, Items dropped: {campaignRuntime.ItemsDropped}).");
                continue;
            }
            // testing.progression retail: the reported move of the hit, for the First Battle's formula
            // (TutorialMissionRuntime.RetailDamage.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) session.Mission?.NoteRetailHit(observation.HitDetail);
            var applied = session.TryApplyTutorialHit(
                combatEvent.AttackerRole,
                combatEvent.TargetRole,
                out var damage);
            if (session.TryTracePlayerCombat(combatEvent))
                ConsoleLog.Info($"Battle[{session.ConnectionId}] player combat event " +
                    $"(Event: {combatEvent.EventId}, Attacker: {combatEvent.AttackerRole}, " +
                    $"Target: {combatEvent.TargetRole}, Applied: {applied}, " +
                    $"Remaining: {(applied ? damage.RemainingHealth : 0)}).");
            if (!applied)
            {
                continue;
            }
            var outboundSequence = unchecked((int)sequence);
            // testing.progression retail: a role of the retail waves carries the Life scale of its body, member or leader
            // (TutorialMissionRuntime.RetailWaves.cs).
            if (session.Mission is { RetailWaves: true } waves) responses.Add(TutorialStageCodec.BuildHealth(outboundSequence, combatEvent.TargetRole, waves.RetailHealthWire(combatEvent.TargetRole, damage.RemainingHealth), maximumRole: 127)); else
            responses.Add(TutorialStageCodec.BuildHealth(
                outboundSequence,
                combatEvent.TargetRole,
                session.IsTutorialFlowPreview
                    ? TutorialOpeningSquads.ToWire(combatEvent.TargetRole,
                        TutorialPlayerHealth.ToWire(combatEvent.TargetRole, damage.RemainingHealth))
                    : damage.RemainingHealth,
                maximumRole: session.IsTutorialFlowPreview ? (byte)127 : TutorialStageCodec.LastHostileRole));
            if (damage.KnockedOut)
            {
                // testing.progression retail: the retail waves fell roles 1..125 and count up to their 245 bodies (TutorialRetailWaves).
                if (session.Mission is { RetailWaves: true }) responses.Add(TutorialStageCodec.BuildDefeat(outboundSequence, combatEvent.TargetRole, maximumRole: TutorialRetailWaves.LastEnemyRole)); else
                // Preview roles include the captain and the opening squad members.
                responses.Add(TutorialStageCodec.BuildDefeat(
                    outboundSequence,
                    combatEvent.TargetRole,
                    maximumRole: session.IsTutorialFlowPreview
                        ? TutorialOpeningSquads.HighestRole
                        : TutorialStageCodec.LastHostileRole));
                // testing.progression retail: the K.O. count up to the retail waves' 245 bodies (TutorialRetailWaves).
                if (session.Mission is { RetailWaves: true }) responses.Add(TutorialStageCodec.BuildKnockoutCount(outboundSequence, damage.KnockoutCount, maximum: TutorialRetailWaves.KnockoutMaximum)); else
                responses.Add(TutorialStageCodec.BuildKnockoutCount(
                    outboundSequence,
                    damage.KnockoutCount,
                    maximum: (ushort)(session.IsTutorialFlowPreview
                        ? TutorialOpeningSquads.KnockoutCeiling
                        : TutorialStageCodec.HostileCount)));
            }
            // testing.progression retail: an accepted hit of the player or on it raises the First Battle's gauge
            // (TutorialMissionRuntime.PveMusou.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && session.Mission is { } musouHit) musouHit.PveMusouAfterHit(combatEvent.AttackerRole, combatEvent.TargetRole, observation.HitDetail, damage.RemainingHealth, outboundSequence, responses);
        }
        // testing.progression retail: every Musou finish (C2S 43) of the First Battle gets event 90 in the same answer
        // (TutorialMissionRuntime.RetailMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is null) session.Mission?.AnswerRetailMusouFinishes(payload, unchecked((int)sequence), responses);
        if (acknowledge)
        {
            responses.Add(TutorialStageCodec.BuildHeartbeatAcknowledgement(
                unchecked((int)sequence)));
        }
        // testing.progression retail: at most one event 38 for the answer, before the poll and the end's packets
        // (TutorialMissionRuntime.PveMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is null) session.Mission?.PveMusouFlush(unchecked((int)sequence), responses);
        responses.AddRange(session.PollMission(unchecked((int)sequence)));
        // testing.progression retail: the special item's Life and Musou in a Campaign battle (Scenario/CampaignRetailEffects.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && session.CampaignRuntime is { } effectsRuntime) Scenario.CampaignRetailEffects.Poll(effectsRuntime, session.CampaignMusou, unchecked((int)sequence), responses);
        if (session.CampaignRuntime is { } runtime)
        {
            var activeBefore = runtime.ActiveGroups;
            responses.AddRange(runtime.Poll(unchecked((int)sequence), session.TutorialElapsedTime));
            if (runtime.ActiveGroups != activeBefore)
                ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign streaming: {runtime.ActiveGroups} groups " +
                    $"({runtime.ActiveRoles} roles) near the player at {runtime.PlayerX}/{runtime.PlayerZ}.");
            if (runtime.Outcome is { } outcome)
                return FinishCampaign(session, runtime, responses, outcome);
        }
        if (session.Mission is { } mission && batchRevision != mission.Revision)
            ConsoleLog.Info($"Battle[{session.ConnectionId}] tutorial flow advanced (Phase: {mission.Phase}, Wave: {mission.WaveEpoch}, KOs: {mission.KnockoutCount}).");
        return FinishWorldUpdate(session, responses);
    }

    public BattleProtocolResult ProcessScheduledUpdate(BattleSessionContext session)
    {
        // testing.progression retail: a quest battle's scheduled wake (Battle.Scenario.QuestBattle).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Scenario.QuestBattle.TryGet(session, out var questWake)) return Scenario.QuestBattle.Scheduled(session, questWake, _gameReturns, _repository);
        var timeout = ProcessTimeout(session);
        if (timeout.Packets.Count != 0) return timeout;
        return FinishWorldUpdate(session, session.PollMission(session.LastWorldEventSequence).ToList());
    }

    /// <summary>The end of a Campaign battle: 64:02 with the outcome code, then 64:03 / 64:04 as for the tutorial.</summary>
    private BattleProtocolResult FinishCampaign(BattleSessionContext session, CampaignBattleRuntime runtime,
        List<byte[]> responses, CampaignBattleOutcome outcome)
    {
        if (session.Admission is not { } admission || !session.TryFinishCampaign())
            return BattleProtocolResult.Many(responses);
        var result = new CampaignBattleResult(admission.AccountId, admission.CharacterId,
            runtime.Plan.Campaign, outcome, runtime.KnockoutCount, session.TutorialElapsedTime ?? TimeSpan.Zero,
            runtime.Plan.ReturnScene, runtime.Plan.ReturnSpawn)
        {
            BasesCaptured = runtime.BasesCaptured,
            OfficersDefeated = runtime.OfficersDefeated,
            FlaskUpgrades = runtime.FlaskUpgrades,
            // testing.spirits campaign: the enemy general's Spirit, for the winner of this session (SpiritCampaign.cs).
            Spirit = SpiritCampaign.SpiritOf(outcome, runtime.EnemyGeneralDown),
        };
        CampaignBattleResults.Arm(result);
        var spiritTaken = false;
        Game.CampaignFrontProgress.Record(runtime.Plan.Campaign, runtime.Plan.Front, runtime.Plan.Side,
            result.IsVictory, result.IsDefeat, runtime.KnockoutCount);
        if (_repository is Persistence.ICampaignRecordRepository records)
        {
            try
            {
                // The Spirit is part of the record itself: one key, one save, one journal line for both.
                if (result.Spirit != 0)
                    spiritTaken = records.RecordCampaignBattle(admission.AccountId, admission.CharacterId,
                        admission.RoomId * 1_000_000_007L + admission.Generation, result.IsVictory, result.IsDefeat,
                        result.KnockoutCount, result.BasesCaptured, result.OfficersDefeated, result.FlaskUpgrades,
                        result.Honor, result.Elapsed, result.Spirit);
                else
                    records.RecordCampaignBattle(admission.AccountId, admission.CharacterId,
                        admission.RoomId * 1_000_000_007L + admission.Generation, result.IsVictory, result.IsDefeat,
                        result.KnockoutCount, result.BasesCaptured, result.OfficersDefeated, result.FlaskUpgrades,
                        result.Honor, result.Elapsed);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ConsoleLog.Warning($"Battle[{session.ConnectionId}] Campaign record was not saved: {exception.Message}");
            }
        }
        if (!_gameReturns.TryArmResults(admission, session.LoginToken, session.RemoteAddress, TimeSpan.FromMinutes(1)))
            ConsoleLog.Warning($"Battle[{session.ConnectionId}] Campaign Results return could not be armed.");
        ConsoleLog.Info($"Battle[{session.ConnectionId}] Campaign {runtime.Plan.Campaign} battle over: {outcome} " +
            $"(64:02 code {(byte)outcome}), K.O.s {runtime.KnockoutCount}, occupied {result.BasesCaptured}, officers " +
            $"{result.OfficersDefeated}, flasks {runtime.FlasksCollected} (upgrades {result.FlaskUpgrades}), buns " +
            $"{runtime.BunsEaten}, honor {result.Honor}, bases [" + string.Join(", ",
                runtime.Plan.Bases.Select(item => $"{item.Index}: owner {runtime.OwnerOf(item.Index)}")) + "].");
        if (SpiritCampaign.EnemyGeneralIn(runtime.Plan) is var general && general != 0)
            ConsoleLog.Info(SpiritCampaign.EndLine(session.ConnectionId, admission.CharacterId, result, general, runtime.EnemyGeneralDown != 0, spiritTaken));
        if (Split.RemotePve.TryHoldCampaignOutcome(session, responses, (byte)outcome)) return BattleProtocolResult.Many(responses);
        var terminalPacketIndex = responses.Count;
        responses.Add(CampaignBattleCodec.BuildOutcome((byte)outcome));
        responses.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary));
        responses.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary));
        return BattleProtocolResult.Terminal(responses, terminalPacketIndex, TimeSpan.FromMilliseconds(500));
    }

    private BattleProtocolResult FinishWorldUpdate(BattleSessionContext session, List<byte[]> responses)
    {
        var timeout = ProcessTimeout(session);
        if (timeout.Packets.Count != 0) return timeout;
        if (session.Admission is { } admission && session.TryCompleteTutorial())
        {
            // Claim the outcome before disk I/O: a winning hit accepted before the deadline must not become a timeout while saving
            // completion.
            if (!session.IsTutorialFlowPreview && _repository.MarkFirstBattleCompleted(
                    admission.AccountId, admission.CharacterId) is null)
                throw new InvalidOperationException("Victorious Battle could not persist tutorial completion.");
            // testing.progression retail: the battle's Honor and the grade go to the character's progress record
            // (Game.Scenario.FirstBattleHonor).
            if (Legacy.Server.Configuration.ProgressionRules.Retail && session.Mission?.RetailEnding is not null) Game.Scenario.FirstBattleHonor.Apply(_repository, session.ConnectionId, session.Result!);
            if (!_gameReturns.TryArmResults(admission, session.LoginToken,
                    session.RemoteAddress, TimeSpan.FromMinutes(1), session.Result!))
                throw new InvalidOperationException("Victorious Battle could not arm its Results return.");
            return BuildTerminalResult(session, responses, completed: true);
        }
        return responses.Count == 0
            ? BattleProtocolResult.None
            : BattleProtocolResult.Many(responses);
    }

    public BattleProtocolResult ProcessTimeout(BattleSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.HasTutorialTimedOut || session.Admission is not { } admission)
            return BattleProtocolResult.None;
        if (!session.TryTimeoutTutorial())
            throw new InvalidOperationException("Timed-out Battle could not enter its terminal state.");
        if (!_gameReturns.TryArmResults(admission, session.LoginToken,
                session.RemoteAddress, TimeSpan.FromMinutes(1), session.Result!))
            throw new InvalidOperationException("Timed-out Battle could not arm its Results return.");
        // A failure may return through Results, but must not grant tutorial completion, rewards or promotion progress.
        return BuildTerminalResult(session, [], completed: false);
    }

    private static BattleProtocolResult BuildTerminalResult(
        BattleSessionContext session, List<byte[]> responses, bool completed)
    {
        // testing.progression retail: the grade S 7 or A 6 of the end and 64:02 selector 1 (TutorialRetailGrade).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && session.Mission?.RetailEnding is not null && session.Result is { } graded) responses.Add(TutorialRetailGrade.BuildEvaluation(session.LastWorldEventSequence, checked((byte)graded.Evaluation))); else
        responses.Add(TutorialStageCodec.BuildQuestEvaluation(session.LastWorldEventSequence, completed));
        var terminalPacketIndex = responses.Count;
        if (Legacy.Server.Configuration.ProgressionRules.Retail && session.Mission?.RetailEnding is not null) responses.Add(TutorialStageCodec.BuildOutcome(TutorialRetailGrade.Selector)); else
        responses.Add(TutorialStageCodec.BuildOutcome(completed ? (byte)1 : (byte)2));
        responses.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary));
        responses.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary));
        // Let the queued evaluation world event reach the client model before 64:02 switches it out of active play and opens the QUEST
        // presenter.
        return BattleProtocolResult.Terminal(responses, terminalPacketIndex, TimeSpan.FromMilliseconds(500));
    }

    private static BattleProtocolResult ProcessProtocolReport(
        BattleSessionContext session,
        ref NetworkPacketReader reader)
    {
        if (session.Phase == BattleSessionPhase.Connected ||
            reader.Remaining > MaximumProtocolReportLength ||
            !reader.TryReadBytes(reader.Remaining, out var report))
        {
            throw new InvalidDataException("Battle protocol report is invalid.");
        }
        BattleCrashReport.Log(session.ConnectionId, report);
        return BattleProtocolResult.None;
    }

    private static byte[] BuildResult(BattleOpcode opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    private static byte[] BuildBodyless(BattleOpcode opcode)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        return writer.ToArray();
    }

    private static int ReadSequence(ref NetworkPacketReader reader)
        => reader.TryReadInt32(out var sequence)
            ? sequence
            : throw new InvalidDataException("Battle packet has no sequence number.");
}
