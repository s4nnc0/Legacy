using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Automatic first-Exit greeting.</summary>
public static class OutdoorIntroductionProtocol
{
    private enum Phase { Armed, Ruler, RulerCleanup, Instructor, Preparation, Stopped, Successor }
    private sealed class Introduction(IGameRepository repository, WorldSnapshot world, int account, int character,
        DateTimeOffset createdAt, byte force, HouseRulerCatalog ruler, int plaza)
    {
        public readonly IGameRepository Repository = repository;
        public readonly WorldSnapshot World = world;
        public readonly int Account = account;
        public readonly int Character = character;
        public readonly DateTimeOffset CreatedAt = createdAt;
        public readonly byte Force = force;
        public readonly HouseRulerCatalog Ruler = ruler;
        public readonly int Plaza = plaza;
        public Phase Phase;
        public bool Synced, Identity, Position, Appearance;
        public int Selector;
        public bool SuccessorDone;
    }
    private static readonly ConditionalWeakTable<GameSessionContext, Introduction> Introductions = new();

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository,
        BattleHandoffRegistry handoffs, BattlePresentation presentation)
    {
        if (request.Length < 2) return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode == GameOpcode.Login)
        {
            Introductions.Remove(session);
            return response;
        }
        if (opcode is not (GameOpcode.SceneInteraction or GameOpcode.SceneLoad or GameOpcode.RoomState or
            GameOpcode.GameSync or GameOpcode.EntityInfo or GameOpcode.EntityPosition or GameOpcode.EntityAppearance or
            GameOpcode.EntityAppearanceVariant11 or GameOpcode.SceneControlReady or GameOpcode.ClientScriptCompletion or
            GameOpcode.QuestRoomDescriptor or GameOpcode.QuestRoomLoadout or GameOpcode.QuestRoomReady or
            GameOpcode.QuestRoomLeave or GameOpcode.QuestRoomClose or GameOpcode.NpcInteraction)) return response;
        if (repository is not IOutdoorIntroductionRepository progress || repository is not IHouseIntroductionRepository house ||
            session.AccountId <= 0 || session.CharacterId <= 0) return response;

        Introductions.TryGetValue(session, out var intro);
        // testing.progression retail: after the First Battle's end the House Exit arms no greeting, no 5730205 and no second Honor, whether
        // or not FirstBattleCompleted was stored.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && (intro is not null || opcode == GameOpcode.SceneInteraction) && Legacy.Server.Game.Scenario.FirstBattleReport.PastFirstBattle(repository, session)) { if (intro is not null) Stop(session, intro); return response; }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || character.FirstBattleCompleted || session.FirstBattleResults.Phase != FirstBattleResultsPhase.None ||
            (intro is not null && (!ReferenceEquals(intro.Repository, repository) || !ReferenceEquals(intro.World, world) ||
                intro.Account != session.AccountId || intro.Character != session.CharacterId || intro.CreatedAt != character.CreatedAt ||
                intro.Force != character.Force)))
        {
            if (intro is not null) Stop(session, intro);
            return response;
        }

        // Arm only from an accepted House Exit, never merely from a town login or NPC click.
        if (intro is null && opcode == GameOpcode.SceneInteraction && request.Length == 10 &&
            session.FirstBattle.Phase == FirstBattlePhase.None && session.OutstandingClientScript is null &&
            house.IsHouseIntroductionCompleted(session.AccountId, session.CharacterId) &&
            character.Force is 1 or 2 or 3 or 5 or 6 or 7 or 8 or 9 or 13 &&
            HouseIntroductionRulers.TryGet(character.Force, out var ruler) &&
            world.TryGetScene(session.CurrentSceneKey, out var source) && source.Kind == SceneKind.House &&
            world.TryGetRoute(source.Id, Read32(request, 6), out var route) && route.To == "west-plaza" &&
            world.TryGetScene(ForceCity.Resolve(route.To, character.Force), out var plaza) &&
            plaza.Kind == SceneKind.Generic && session.PendingSceneKey == plaza.Key &&
            HasReply(response, request, opcode, 0))
        {
            intro = new(repository, world, session.AccountId, session.CharacterId, character.CreatedAt, character.Force, ruler, plaza.Key);
            Introductions.Add(session, intro);
            ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit armed: character={character.Id}, Ruler={ruler}, plaza=0x{plaza.Key:X8}.");
            return response;
        }
        // testing.progression retail: a QUEST room of 573 left (0806) or closed (080D) before a won First Battle forgets this exit's
        // introduction, so the next House Exit arms it again.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && intro is not null && opcode is GameOpcode.QuestRoomLeave or GameOpcode.QuestRoomClose) return ForgetLeftRoom(session, request, response, intro);
        if (intro is null || intro.Phase == Phase.Stopped) return response;
        if (intro.Phase == Phase.Preparation)
            return ContinuePreparation(session, request, response, intro);
        if (session.FirstBattle.Phase != FirstBattlePhase.None ||
            (session.PendingSceneKey != 0 && session.PendingSceneKey != intro.Plaza))
        {
            Stop(session, intro);
            return response;
        }
        if (session.CurrentSceneKey != intro.Plaza || session.PendingSceneKey != 0)
        {
            if (session.PendingSceneKey != intro.Plaza) Stop(session, intro);
            return response;
        }

        if (opcode == GameOpcode.GameSync && request.Length == 10 && Read32(request, 6) == intro.Plaza &&
            response.Frames.Count == 1 && response.Frames[0].Packets.Count > 0 &&
            IsReply(response.Frames[0].Packets[0], request, opcode, 0))
        {
            if (!world.TryGetScene(intro.Plaza, out var scene)) return response;
            var original = GameWireCodec.BuildStaticNpcScripts(scene.StaticNpcScripts);
            // Each original greeting constructs its own actor with command34.
            var constructors = scene.StaticNpcScripts.Where(item => item is not (2010000450 or 2010000163)).ToArray();
            var replacement = GameWireCodec.BuildStaticNpcScripts(constructors);
            var packets = response.Frames[0].Packets.Select(packet => packet.AsSpan().SequenceEqual(original) ? replacement : packet).ToArray();
            if (!packets.Any(packet => ReferenceEquals(packet, replacement)))
            {
                Stop(session, intro);
                return response;
            }
            if (!intro.Synced)
                ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit roster: {constructors.Length} unrelated static scripts; general slot0 and Instructor slot3 are constructed once by their original greetings.");
            intro.Synced = true;
            return new([response.Frames[0] with { Packets = packets }]);
        }
        if (!intro.Synced) return response;
        if (intro.Phase == Phase.RulerCleanup && opcode == GameOpcode.SceneControlReady && request.Length == 2 &&
            SingleReply(response, out var cleanup) && cleanup.AsSpan().SequenceEqual(GameWireCodec.BuildSceneControlReady()))
        {
            if (session.OutstandingClientScript is not null || session.ClickMenuOpen || session.PendingFarewellRemoval != 0 ||
                session.Lieutenants.FarewellEntityId != 0 || !progress.IsRulerGreetingCompleted(intro.Account, intro.Character))
            {
                Stop(session, intro);
                return response;
            }
            if (Legacy.Server.Configuration.ProgressionRules.Retail && !intro.SuccessorDone) return StartSuccessor(session, intro, response); else
            return StartInstructor(session, intro, response);
        }
        // testing.progression retail: the 1114 of 5730185.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && opcode == GameOpcode.ClientScriptCompletion && intro.Phase == Phase.Successor) return SuccessorCompleted(session, request, response, intro); else
        if (opcode == GameOpcode.ClientScriptCompletion)
        {
            if (intro.Phase is not (Phase.Ruler or Phase.Instructor) || request.Length != 14 ||
                Read32(request, 10) != intro.Selector || !SingleReply(response, out var ack) || !IsReply(ack, request, opcode, 1)) return response;
            if (Read32(request, 6) != 0 || session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0)
            {
                // testing.progression retail: the Instructor's 5730108 / 5730205 hold their VM with command 48, so a 1114 that stages no
                // room gets a 680B of the plaza.
                if (Legacy.Server.Configuration.ProgressionRules.Retail && intro.Phase == Phase.Instructor) return ReleaseHeldInstructor(session, intro, response);
                Stop(session, intro);
                return response;
            }
            if (intro.Phase == Phase.Ruler)
            {
                try
                {
                    if (!progress.TryCompleteRulerGreetingAndGrantWeapon(intro.Account, intro.Character, intro.CreatedAt))
                    {
                        Stop(session, intro);
                        return response;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Stop(session, intro);
                    ConsoleLog.Warning($"Game[{session.ConnectionId}] first Exit weapon/progress save failed ({exception.GetType().Name}); retry after reconnect.");
                    return response;
                }
                intro.Phase = Phase.RulerCleanup;
                ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: general completed; weapon committed, waiting for native6819 cleanup before Instructor.");
                return response;
            }
            if (!progress.IsRulerGreetingCompleted(intro.Account, intro.Character) ||
                !world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) || preparation.Kind != SceneKind.QuestRoom ||
                session.LoginToken.Length != LoginTicketRegistry.TokenLength)
            {
                // testing.progression retail: as above, the held 5730108 / 5730205 get a 680B of the plaza when no room can be staged.
                if (Legacy.Server.Configuration.ProgressionRules.Retail) return ReleaseHeldInstructor(session, intro, response);
                Stop(session, intro);
                return response;
            }
            // Server-authorized automatic acceptance uses the same task573 state machine.
            var battle = session.FirstBattle;
            battle.Issue(intro.Character, intro.Plaza, OutdoorIntroductionWireCodec.InstructorEntity);
            if (!battle.TryOffer(intro.Character, intro.Plaza, OutdoorIntroductionWireCodec.InstructorEntity) ||
                !battle.TryAccept(intro.Character, intro.Plaza, OutdoorIntroductionWireCodec.InstructorEntity, out var handle) ||
                !battle.TryFinalize(intro.Character, intro.Plaza, OutdoorIntroductionWireCodec.InstructorEntity, handle) ||
                !battle.TryCompleteDialogue(intro.Character, intro.Plaza))
                throw new InvalidOperationException("Automatic first-Exit task could not stage its validated QUEST room.");
            intro.Phase = Phase.Preparation;
            session.Lieutenants.ClearFarewell();
            session.ClickMenuOpen = false;
            session.PendingSceneKey = preparation.Key;
            session.PendingSpawn = preparation.Spawn;
            ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor5730108 completed; staging task573 QUEST room {handle}, awaiting native Confirm.");
            return new([.. response.Frames, GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(preparation))]);
        }

        if (opcode is GameOpcode.RoomState or GameOpcode.SceneLoad)
        {
            Stop(session, intro);
            return response;
        }
        if (!SingleReply(response, out var reply)) return response;
        byte[]? hydrated = null;
        if (opcode is GameOpcode.EntityInfo or GameOpcode.EntityPosition or GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11)
        {
            if (request.Length != 10 || Read32(request, 6) != GameWireCodec.PlayerEntityId || reply.Length < 14 ||
                !IsReply(reply, request, opcode, 0) || Read32(reply, 10) != GameWireCodec.PlayerEntityId) return response;
            if (opcode == GameOpcode.EntityInfo)
            {
                try { hydrated = HouseIntroductionWireCodec.WithPlayerContext(reply, intro.Ruler, character.Name, character.ServerId); }
                catch (ArgumentException) { intro.Identity = false; return response; }
                intro.Identity = true;
            }
            else if (opcode == GameOpcode.EntityPosition) intro.Position = reply.Length == 22;
            else intro.Appearance = reply.Length == 47 && BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(14)) == 31;
        }
        else if (opcode != GameOpcode.SceneControlReady || request.Length != 2 ||
            !reply.AsSpan().SequenceEqual(GameWireCodec.BuildSceneControlReady())) return response;

        var output = hydrated is null ? response : new GameProtocolResult([response.Frames[0] with { Packets = [hydrated] }]);
        if (intro.Phase != Phase.Armed || !intro.Identity || !intro.Position || !intro.Appearance ||
            session.OutstandingClientScript is not null || session.ClickMenuOpen || session.PendingFarewellRemoval != 0 ||
            session.Lieutenants.FarewellEntityId != 0) return output;
        // testing.progression retail: an exit after the greeting and before a won First Battle starts 5730205, not 5730108 again.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && progress.IsRulerGreetingCompleted(intro.Account, intro.Character)) return StartRepeatedInstructor(session, intro, output); else
        if (progress.IsRulerGreetingCompleted(intro.Account, intro.Character)) return StartInstructor(session, intro, output);
        intro.Phase = Phase.Ruler;
        intro.Selector = OutdoorIntroductionWireCodec.RulerSelector(intro.Ruler);
        OwnScript(session, intro);
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: starting {intro.Ruler} selector{intro.Selector}, three original messages, slot0.");
        return Append(output, OutdoorIntroductionWireCodec.BuildRulerStart(intro.Ruler));
    }

    private static GameProtocolResult ContinuePreparation(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, Introduction intro)
    {
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (session.FirstBattle.CharacterId != intro.Character || session.FirstBattle.SourceSceneKey != intro.Plaza ||
            session.FirstBattle.Target != OutdoorIntroductionWireCodec.InstructorEntity ||
            session.FirstBattle.Phase is FirstBattlePhase.None or FirstBattlePhase.Leaving ||
            (session.PendingSceneKey != 0 && session.PendingSceneKey != FirstBattleWireCodec.PreparationSceneKey) ||
            (session.CurrentSceneKey != FirstBattleWireCodec.PreparationSceneKey &&
                session.PendingSceneKey != FirstBattleWireCodec.PreparationSceneKey))
        {
            Stop(session, intro);
            return response;
        }
        if (intro.Phase == Phase.Preparation && opcode == GameOpcode.QuestRoomDescriptor && request.Length == 10 &&
            (Legacy.Server.Configuration.ProgressionRules.Retail ? Legacy.Server.Game.Scenario.QuestRoomSession.AdmitsFirstDescriptor(Read32(request, 6)) : Read32(request, 6) == 0) && session.CurrentSceneKey == FirstBattleWireCodec.PreparationSceneKey &&
            session.PendingSceneKey == 0 && session.FirstBattle.Phase == FirstBattlePhase.PreparationActive &&
            SingleReply(response, out var refused) && IsReply(refused, request, opcode, -1) &&
            intro.Repository.GetCharacter(intro.Account, intro.Character) is { } character &&
            session.FirstBattle.TryDescribePreparation(intro.Character))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] automatic QUEST descriptor initializes native room0 as owned room{session.FirstBattle.Handle}.");
            return GameProtocolResult.One(FirstBattleLobbyCodec.BuildDescriptor(Read32(request, 2), session.FirstBattle.Handle, character));
        }
        // Loadout hydration is not readiness.
        return response;
    }

    private static GameProtocolResult StartInstructor(GameSessionContext session, Introduction intro, GameProtocolResult response)
    {
        intro.Phase = Phase.Instructor;
        intro.Selector = OutdoorIntroductionWireCodec.InstructorSelector;
        OwnScript(session, intro);
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: starting Instructor5730108 at slot3; Bronze Spear grant already committed.");
        return Append(response, OutdoorIntroductionWireCodec.BuildInstructorStart());
    }
    /// <summary>
    /// Script 5730185, entity slot 1 the player, after the greeting's cleanup 6819; its 1114 {0, 5730185} and the 6819 the end of its VM
    /// sends next start 5730108.
    /// </summary>
    private static GameProtocolResult StartSuccessor(GameSessionContext session, Introduction intro, GameProtocolResult response)
    {
        intro.Phase = Phase.Successor;
        intro.Selector = Legacy.Server.Game.Scenario.FirstBattleReport.SuccessorSelector;
        OwnScript(session, intro);
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: starting {intro.Selector} (text 1178:6, the Ruler departs) before the Instructor.");
        return Append(response, ClientScriptArguments.BuildStartWithEntity(intro.Selector, 1, GameWireCodec.PlayerEntityId));
    }

    private static GameProtocolResult SuccessorCompleted(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, Introduction intro)
    {
        if (request.Length != 14 || Read32(request, 10) != intro.Selector || !SingleReply(response, out var ack) ||
            !IsReply(ack, request, GameOpcode.ClientScriptCompletion, 1)) return response;
        if (Read32(request, 6) != 0 || session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0)
        {
            Stop(session, intro);
            return response;
        }
        intro.SuccessorDone = true;
        intro.Phase = Phase.RulerCleanup;
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: {intro.Selector} completed; the next 6819 starts the Instructor.");
        return response;
    }

    /// <summary>
    /// Script 5730205, entity slot 1 the player: its 1114 {0, 5730205} comes without a 6819 and stages the QUEST room as 5730108's does.
    /// </summary>
    private static GameProtocolResult StartRepeatedInstructor(GameSessionContext session, Introduction intro, GameProtocolResult response)
    {
        intro.Phase = Phase.Instructor;
        intro.Selector = Legacy.Server.Game.Scenario.FirstBattleReport.RepeatedInstructorSelector;
        OwnScript(session, intro);
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit again before a won First Battle: starting Instructor{intro.Selector}; no greeting, no second spear.");
        return Append(response, ClientScriptArguments.BuildStartWithEntity(intro.Selector, 1, GameWireCodec.PlayerEntityId));
    }

    /// <summary>
    /// testing.progression retail: the QUEST room this exit staged, left with 0806 or closed with 080D before a won First Battle.
    /// </summary>
    private static GameProtocolResult ForgetLeftRoom(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        Introduction intro)
    {
        var output = intro.Phase == Phase.Preparation ? ContinuePreparation(session, request, response, intro) : response;
        if (intro.Phase is not (Phase.Preparation or Phase.Stopped) ||
            session.FirstBattle.Phase is not (FirstBattlePhase.None or FirstBattlePhase.Leaving))
            return output;
        Stop(session, intro);
        Introductions.Remove(session);
        ConsoleLog.Info($"Game[{session.ConnectionId}] first Exit: the QUEST room was left before a won First Battle ({session.FirstBattle.Phase}); the next House Exit arms the Instructor again.");
        return output;
    }

    /// <summary>
    /// testing.progression retail: the Instructor's 5730108 and 5730205 run command 48 before their 12, so after their 1114 the VM still
    /// holds the conversation until a 680B resets it.
    /// </summary>
    private static GameProtocolResult ReleaseHeldInstructor(GameSessionContext session, Introduction intro, GameProtocolResult response)
    {
        Stop(session, intro);
        if (session.PendingSceneKey != 0 || session.CurrentSceneKey != intro.Plaza || !intro.World.TryGetScene(intro.Plaza, out var plaza))
            return response;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = plaza.Key;
        session.PendingSpawn = session.Spawn;
        ConsoleLog.Warning($"Game[{session.ConnectionId}] first Exit: the 1114 of {intro.Selector} staged no QUEST room; 680B of {plaza.Id} releases its held conversation.");
        return new([.. response.Frames, GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(plaza))]);
    }

    private static void OwnScript(GameSessionContext session, Introduction intro)
    {
        session.OutstandingClientScript = intro.Selector;
        session.StartedClientScripts.Add(intro.Selector);
    }
    private static void Stop(GameSessionContext session, Introduction intro)
    {
        if (intro.Selector != 0 && session.OutstandingClientScript == intro.Selector) session.OutstandingClientScript = null;
        intro.Phase = Phase.Stopped;
    }
    private static GameProtocolResult Append(GameProtocolResult response, byte[] packet)
        => new([response.Frames[0] with { Packets = [.. response.Frames[0].Packets, packet] }]);
    private static bool SingleReply(GameProtocolResult response, out byte[] packet)
    {
        packet = [];
        if (response.Frames.Count != 1 || response.Frames[0].Packets.Count != 1 || response.Frames[0].Delay != TimeSpan.Zero ||
            response.Frames[0].CanSend is not null || response.Frames[0].Cancellation.CanBeCanceled) return false;
        packet = response.Frames[0].Packets[0];
        return true;
    }
    private static int Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);
    private static bool HasReply(GameProtocolResult response, ReadOnlySpan<byte> request, GameOpcode opcode, int result)
    {
        foreach (var frame in response.Frames)
            foreach (var packet in frame.Packets)
                if (IsReply(packet, request, opcode, result)) return true;
        return false;
    }
    private static bool IsReply(ReadOnlySpan<byte> reply, ReadOnlySpan<byte> request, GameOpcode opcode, int result)
        => reply.Length >= 10 && request.Length >= 6 && BinaryPrimitives.ReadUInt16BigEndian(reply) == (ushort)opcode &&
            reply.Slice(2, 4).SequenceEqual(request.Slice(2, 4)) && Read32(reply, 6) == result;
}
