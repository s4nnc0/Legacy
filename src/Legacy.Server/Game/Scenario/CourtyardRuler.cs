using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class CourtyardRuler
{
    /// <summary>The key of the move's save (one a character).</summary>
    public const string MoveKey = "573/courtyard";

    /// <summary>The key of the save at the end of the ruler's scene (one a character).</summary>
    public const string SceneKey = "573/ruler";

    /// <summary>Quest 574, "Upgrading with Flasks", accepted by the A scene.</summary>
    public const ushort FlasksQuest = 574;

    /// <summary>No 6819 after the panel: the first C2S this long after its close moves the character instead.</summary>
    public const long FallbackMilliseconds = 2000;

    /// <summary>The clock of the fallback (milliseconds).</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private static readonly Dictionary<HouseRulerCatalog, (int A, int S)> Scenes = new()
    {
        [HouseRulerCatalog.CaoCao] = (5730347, 5730371),
        [HouseRulerCatalog.LuBu] = (5730348, 5730372),
        [HouseRulerCatalog.LiuBei] = (5730349, 5730373),
        [HouseRulerCatalog.SunJian] = (5730350, 5730374),
        [HouseRulerCatalog.SunQuan] = (5730351, 5730375),
        [HouseRulerCatalog.DongZhuo] = (5730352, 5730376),
        [HouseRulerCatalog.YuanShao] = (5730353, 5730377),
        [HouseRulerCatalog.SunCe] = (5730354, 5730378),
        [HouseRulerCatalog.MaChao] = (5730393, 5730396),
        [HouseRulerCatalog.CaoPi] = (5730423, 5730426),
    };

    private static readonly ConditionalWeakTable<GameSessionContext, State> States = new();

    /// <summary>The ruler's scene of <paramref name="force"/> for the grade: S (7) the Musou Board, any other grade (0 too) A.</summary>
    public static bool TrySelector(byte force, byte evaluation, out int selector)
    {
        selector = 0;
        if (!HouseIntroductionRulers.TryGet(force, out var ruler) || !Scenes.TryGetValue(ruler, out var scenes))
            return false;
        selector = evaluation == FirstBattleReport.GradeS ? scenes.S : scenes.A;
        return true;
    }

    public static bool TryCourtyard(WorldSnapshot world, byte force, out Scene courtyard, out SceneSpawn arrival)
    {
        ArgumentNullException.ThrowIfNull(world);
        arrival = new SceneSpawn(0, 0, 0, 0);
        if (!world.TryGetScene(ForceCity.Resolve("courtyard", force), out courtyard!) || courtyard.Kind != SceneKind.Generic ||
            !CityCourtyard.TryGetCity(courtyard.Key, out var city) || city.CourtyardKey != courtyard.Key ||
            !CityArrivals.TryGet(courtyard.Key, ArrivalDoor.CentralPlaza, out var door))
            return false;
        arrival = CityArrivals.SpawnOf(door);
        return true;
    }

    /// <summary>The answer with this type's rules; every other answer is the object it is.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, byte[] request, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        if (request.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(request);
        State? state;
        switch (opcode)
        {
            case SettlementCodec.RewardPanel when request.Length == SettlementCodec.RequestLength:
                PanelAnswered(session, request, response);
                return response;
            case SettlementCodec.Decisions when request.Length >= 8:
                if (Replied(response, request, SettlementCodec.Decisions, 0))
                    Closed(session, "S2C 0360 {seq, 0}");
                return response;
            case (ushort)GameOpcode.GameSync when request.Length == 10:
                Synced(session, request, response, world, repository);
                return response;
            case (ushort)GameOpcode.EntityInfo or (ushort)GameOpcode.EntityPosition or (ushort)GameOpcode.EntityAppearance or
                (ushort)GameOpcode.EntityAppearanceVariant11 when request.Length == 10 && Read32(request, 6) == GameWireCodec.PlayerEntityId:
                if (!States.TryGetValue(session, out state))
                    return response;
                Hydrated(session, state, request, response, (GameOpcode)opcode);
                return Start(session, state, response, world, repository);
            case (ushort)GameOpcode.SceneControlReady when request.Length == 2:
                if (!States.TryGetValue(session, out state))
                    return response;
                if (ClosedAt(state) is not null)
                    return Move(session, state, response, world, repository, fallback: false);
                return Start(session, state, response, world, repository);
            case (ushort)GameOpcode.ClientScriptCompletion when request.Length == 14:
                if (States.TryGetValue(session, out state))
                    Completed(session, state, request, response, repository);
                return response;
        }
        if (!States.TryGetValue(session, out state))
            return response;
        if (Stages(response))
        {
            lock (state.Gate)
                state.ClosedAt = null;
            return response;
        }
        // No 6819 came after the panel's close: the first C2S at least FallbackMilliseconds later moves the character.
        if (ClosedAt(state) is { } at && Clock() - at >= FallbackMilliseconds)
            return Move(session, state, response, world, repository, fallback: true);
        return response;
    }

    // ---- the panel

    private static void PanelAnswered(GameSessionContext session, byte[] request, GameProtocolResult response)
    {
        foreach (var packet in response.Frames.SelectMany(frame => frame.Packets))
        {
            if (packet.Length < 10 || BinaryPrimitives.ReadUInt16BigEndian(packet) != SettlementCodec.RewardPanel ||
                !packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)))
                continue;
            if (packet.Length == 10 && Read32(packet, 6) < 0)
                Closed(session, "S2C 035D {seq, -1}");
            else if (States.TryGetValue(session, out var state))
                lock (state.Gate)
                    state.ClosedAt = null;
            return;
        }
    }

    private static void Closed(GameSessionContext session, string how)
    {
        var state = States.GetValue(session, _ => new State());
        lock (state.Gate)
            state.ClosedAt = Clock();
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): the reward panel closed with {how}; the next 6819 in a plaza moves a settled report to the Courtyard.");
    }

    private static long? ClosedAt(State state)
    {
        lock (state.Gate)
            return state.ClosedAt;
    }

    // ---- the move (680B)

    private static GameProtocolResult Move(GameSessionContext session, State state, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository, bool fallback)
    {
        if (session.PendingSceneKey != 0 || session.OutstandingClientScript is not null || Stages(response))
            return response;
        string? stop = null;
        var progress = ProgressOf(repository, session);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        Scene? courtyard = null;
        var arrival = new SceneSpawn(0, 0, 0, 0);
        if (!FirstBattleReport.IsPlaza(session.CurrentSceneKey) || !world.TryGetScene(session.CurrentSceneKey, out var plaza) || plaza.Kind != SceneKind.Generic)
            stop = $"0x{session.CurrentSceneKey:X8} is no plaza";
        else if (progress is not { Stage: ScenarioStage.Report573 })
            stop = progress is null ? "no progress record" : null;
        else if (!FirstBattleReward.IsSettled(session, progress))
            stop = "the reward is not decided for good (FirstBattleReward.IsSettled); the next arrival in a plaza plays the report again";
        else if (character is null || !TryCourtyard(world, character.Force, out courtyard, out arrival))
            stop = $"no Courtyard for force {character?.Force.ToString() ?? "?"}";
        if (stop is not null || progress is not { Stage: ScenarioStage.Report573 } || character is null || courtyard is null)
        {
            lock (state.Gate)
                state.ClosedAt = null;
            if (stop is not null)
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): no move after the reward panel: {stop}.");
            return response;
        }
        var store = CharacterProgressStore.Of(repository);
        RewardResult? saved;
        try
        {
            // The Dojo enrolment with the move (A and S), one save with the Stage.
            saved = store?.TryApplyReward(CharacterProgressIdentity.Of(character), MoveKey,
                new RewardGrant { Stage = ScenarioStage.Courtyard, DojoEnrolled = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            lock (state.Gate)
                state.ClosedAt = Clock();
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): the move was not saved ({exception.GetType().Name}); no 680B, " +
                "the character stays in the plaza (the next 6819 tries again).");
            return response;
        }
        lock (state.Gate)
            state.ClosedAt = null;
        if (saved is not ({ Outcome: RewardOutcome.Applied } or { Outcome: RewardOutcome.AlreadyApplied, Progress.Stage: ScenarioStage.Courtyard }))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): the move was not saved ({saved?.Outcome.ToString() ?? "no progress records"}); no 680B.");
            return response;
        }
        // The fields StageScene sets (GameProtocolProcessor): the farewell and the click menu end, the Courtyard waits for its GameSync.
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = courtyard.Key;
        session.PendingSpawn = arrival;
        var text = $"Game[{session.ConnectionId}] Courtyard (retail): {(fallback ? $"no 6819 within {FallbackMilliseconds} ms of the panel's close; this C2S" : "the 6819 after the reward panel")} " +
            $"moves the character to the Courtyard 0x{courtyard.Key:X8} at ({arrival.X}, {arrival.Z}, height {arrival.Height}): Stage Courtyard, " +
            "Dojo enrolled; 680B in a frame of its own.";
        if (fallback) ConsoleLog.Warning(text); else ConsoleLog.Info(text);
        return new GameProtocolResult([.. response.Frames, GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(courtyard))]);
    }

    // ---- the arrival (7602)

    private static void Synced(GameSessionContext session, byte[] request, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository)
    {
        var key = Read32(request, 6);
        State? state = null;
        if (States.TryGetValue(session, out var known))
        {
            state = known;
            lock (state.Gate)
            {
                state.ClosedAt = null;
                state.Scene = 0;
                state.Synced = state.Identity = state.Position = state.Appearance = state.Started = false;
                state.Selector = null;
                state.AfterFlasks = false;
                state.AfterBases = false;
                state.AfterItems = false;
            }
        }
        if (session.CurrentSceneKey != key || session.PendingSceneKey != 0 || !Replied(response, request, (ushort)GameOpcode.GameSync, 0) ||
            !CityCourtyard.TryGetCity(key, out var city) || city.CourtyardKey != key ||
            repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character ||
            !TryCourtyard(world, character.Force, out var courtyard, out _) || courtyard.Key != key ||
            ProgressOf(repository, session) is not { } synced ||
            // testing.progression retail: after quest 574 the arrival plays the ruler's next scene (FlasksReport).
            synced.Stage != ScenarioStage.Courtyard && !FlasksReport.Arrives(synced) &&
            // testing.progression retail: after quest 545 the arrival plays the ruler's scene after it (BasesReport).
            !BasesReport.Arrives(synced) &&
            !ItemsReport.Arrives(synced))
            return;
        state ??= States.GetValue(session, _ => new State());
        lock (state.Gate)
        {
            state.Scene = key;
            state.Synced = true;
        }
    }

    private static void Hydrated(GameSessionContext session, State state, byte[] request, GameProtocolResult response, GameOpcode opcode)
    {
        foreach (var packet in response.Frames.SelectMany(frame => frame.Packets))
        {
            if (packet.Length < 14 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)opcode ||
                !packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) || Read32(packet, 6) != 0 ||
                Read32(packet, 10) != GameWireCodec.PlayerEntityId)
                continue;
            lock (state.Gate)
            {
                if (!state.Synced || state.Scene != session.CurrentSceneKey)
                    return;
                if (opcode == GameOpcode.EntityInfo)
                    state.Identity = true;
                else if (opcode == GameOpcode.EntityPosition)
                    state.Position = packet.Length == 22;
                else
                    state.Appearance = packet.Length == 47 && BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(14)) == 31;
            }
            return;
        }
    }

    private static GameProtocolResult Start(GameSessionContext session, State state, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository)
    {
        lock (state.Gate)
        {
            if (!state.Synced || state.Started || state.Scene != session.CurrentSceneKey || !state.Identity || !state.Position || !state.Appearance)
                return response;
        }
        if (response.Frames.Count == 0 || session.PendingSceneKey != 0 || session.OutstandingClientScript is not null || session.ClickMenuOpen ||
            session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0 || session.FirstBattle.Phase != FirstBattlePhase.None ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene))
            return response;
        var progress = ProgressOf(repository, session);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        // testing.progression retail: after quest 574 the ruler's scene 5740209..5740218 by the force, nothing saved (FlasksReport).
        if (character is not null && FlasksReport.Arrives(progress)) return StartAfterFlasks(session, state, response, scene, character); else
        // testing.progression retail: after quest 545 the ruler's scene 5450210 / 5450217 / 5450212 by the force, nothing saved
        // (BasesReport).
        if (character is not null && BasesReport.Arrives(progress)) return StartAfterBases(session, state, response, scene, character); else
        if (character is not null && ItemsReport.Arrives(progress)) return StartAfterItems(session, state, response, scene); else
        if (progress is not { Stage: ScenarioStage.Courtyard } || character is null)
        {
            lock (state.Gate)
                state.Synced = false;
            return response;
        }
        var s = progress.FirstBattleEvaluation == FirstBattleReport.GradeS;
        if (!TrySelector(character.Force, progress.FirstBattleEvaluation, out var selector))
        {
            lock (state.Gate)
                state.Started = true;
            // A force without a ruler has no scene: its record is written at once, so the character does not stay at Courtyard.
            var outcome = Save(session, character, s, repository);
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): force {character.Force} has no ruler's scene; no 7602, " +
                $"{(s ? "the Musou Board" : $"quest {FlasksQuest}")} saved at once ({outcome}).");
            return response;
        }
        lock (state.Gate)
        {
            state.Started = true;
            state.Selector = selector;
            state.S = s;
        }
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): arrival in 0x{scene.Key:X8} (Stage Courtyard, grade " +
            $"{progress.FirstBattleEvaluation}) starts the ruler's scene {selector}, entity slot 1 the player.");
        // The blob as the introduction's (slot 1 = the player): no command of the ruler's scenes reads a slot.
        var start = ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        var frames = response.Frames.ToArray();
        var last = frames.Length - 1;
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        return response with { Frames = frames };
    }

    /// <summary>The ruler's scene after 574 (FlasksReport): once an arrival, the player in slot 1, the start last in the frame.</summary>
    private static GameProtocolResult StartAfterFlasks(GameSessionContext session, State state, GameProtocolResult response, Scene scene, Character character)
    {
        if (!FlasksReport.TryRulerScene(character.Force, out var selector))
        {
            lock (state.Gate)
                state.Started = true;
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): force {character.Force} has no ruler's scene after 574; none started.");
            return response;
        }
        lock (state.Gate)
        {
            state.Started = true;
            state.Selector = selector;
            state.AfterFlasks = true;
        }
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): arrival in 0x{scene.Key:X8} after 574 (Done) starts the ruler's scene {selector}, " +
            "entity slot 1 the player; nothing is saved.");
        var start = ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        var frames = response.Frames.ToArray();
        var last = frames.Length - 1;
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        return response with { Frames = frames };
    }

    /// <summary>
    /// The ruler's scene after 545 (BasesReport): once an arrival, the player in slot 1, the start last in the frame; nothing saved.
    /// </summary>
    private static GameProtocolResult StartAfterBases(GameSessionContext session, State state, GameProtocolResult response, Scene scene, Character character)
    {
        if (!BasesReport.TryRulerScene(character.Force, out var selector))
        {
            lock (state.Gate)
                state.Started = true;
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): force {character.Force} has no ruler's scene after 545; none started.");
            return response;
        }
        lock (state.Gate)
        {
            state.Started = true;
            state.Selector = selector;
            // The ruler's scene after 545 saves nothing either.
            state.AfterFlasks = true;
            state.AfterBases = true;
        }
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): arrival in 0x{scene.Key:X8} after 545 (Done) starts the ruler's scene {selector}, " +
            "entity slot 1 the player; nothing is saved.");
        var start = ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        var frames = response.Frames.ToArray();
        var last = frames.Length - 1;
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        return response with { Frames = frames };
    }

    /// <summary>
    /// 5460206 after 546's battle (ItemsReport): once an arrival, the player in slot 1, the start last in the frame; nothing saved.
    /// </summary>
    private static GameProtocolResult StartAfterItems(GameSessionContext session, State state, GameProtocolResult response, Scene scene)
    {
        const int selector = ItemsReport.CourtyardSelector;
        lock (state.Gate)
        {
            state.Started = true;
            state.Selector = selector;
            state.AfterItems = true;
        }
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): arrival in 0x{scene.Key:X8} with 546 Won starts {selector} " +
            "(\"Talk to the Instructor.\"), entity slot 1 the player; nothing is saved.");
        var start = ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        var frames = response.Frames.ToArray();
        var last = frames.Length - 1;
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        return response with { Frames = frames };
    }

    // ---- the end (1114)

    private static void Completed(GameSessionContext session, State state, byte[] request, GameProtocolResult response, IGameRepository repository)
    {
        var result = Read32(request, 6);
        var selector = Read32(request, 10);
        bool s;
        lock (state.Gate)
        {
            if (state.Selector != selector)
                return;
            s = state.S;
        }
        if (!Replied(response, request, (ushort)GameOpcode.ClientScriptCompletion, 1))
            return;
        bool afterFlasks, afterBases, afterItems;
        lock (state.Gate)
        {
            state.Selector = null;
            afterFlasks = state.AfterFlasks;
            afterBases = state.AfterBases;
            afterItems = state.AfterItems;
        }
        // 5460206 after 546's battle saves nothing (ItemsReport).
        if (afterItems)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): 1114 of {selector} after 546's battle (result {result}); nothing saved.");
            return;
        }
        // The ruler's scene after 545 saves nothing (BasesReport).
        if (afterBases)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): 1114 of the ruler's scene after 545 ({selector}, result {result}); nothing saved.");
            return;
        }
        // The ruler's scene after 574 saves nothing.
        if (afterFlasks)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard (retail): 1114 of the ruler's scene after 574 ({selector}, result {result}); nothing saved.");
            return;
        }
        if (result != 0)
        {
            // Both scenes end with 12 1 0; another result is not their end: nothing saved, the next arrival plays the scene again.
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Courtyard (retail): 1114 of {selector} with result {result}; nothing saved.");
            return;
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var outcome = character is null ? "no character" : Save(session, character, s, repository);
        var text = $"Game[{session.ConnectionId}] Courtyard (retail): 1114 of the ruler's scene {selector}: " +
            $"{(s ? "the Musou Board, Stage Items546" : $"quest {FlasksQuest} accepted, Stage Flasks574")} ({outcome}).";
        if (outcome is nameof(RewardOutcome.Applied) or nameof(RewardOutcome.AlreadyApplied)) ConsoleLog.Info(text); else ConsoleLog.Warning(text);
    }

    /// <summary>The save at the end of the ruler's scene.</summary>
    private static string Save(GameSessionContext session, Character character, bool s, IGameRepository repository)
    {
        var store = CharacterProgressStore.Of(repository);
        if (store is null)
            return "no progress records";
        var grant = s
            ? new RewardGrant { MusouBoardHeld = true, Stage = ScenarioStage.Items546 }
            : new RewardGrant { AcceptQuest = FlasksQuest, QuestAcceptedAt = DateTimeOffset.UtcNow, Stage = ScenarioStage.Flasks574 };
        try
        {
            return store.TryApplyReward(CharacterProgressIdentity.Of(character), SceneKey, grant).Outcome.ToString();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"the storage failed ({exception.GetType().Name}); Stage stays Courtyard, the next arrival plays the scene again";
        }
    }

    private static bool Stages(GameProtocolResult response) =>
        response.Frames.Any(frame => frame.Packets.Any(packet => packet.Length >= 2 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTransition));

    private static bool Replied(GameProtocolResult response, byte[] request, ushort opcode, int result) =>
        response.Frames.SelectMany(frame => frame.Packets).Any(packet => packet.Length >= 10 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet) == opcode && packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) &&
            Read32(packet, 6) == result);

    private static CharacterProgress? ProgressOf(IGameRepository repository, GameSessionContext session)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);

    private sealed class State
    {
        public readonly Lock Gate = new();
        public long? ClosedAt;
        public int Scene;
        public bool Synced, Identity, Position, Appearance, Started, S, AfterFlasks, AfterBases, AfterItems;
        public int? Selector;
    }
}
