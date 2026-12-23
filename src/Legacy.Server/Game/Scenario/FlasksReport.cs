using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class FlasksReport
{
    /// <summary>The Instructor's report of 574 (command 45, the reward panel).</summary>
    public const int ReportSelector = 5740204;

    /// <summary>The House's line after 574's report (S2C 035F).</summary>
    public const int HouseSelector = 5740205;

    /// <summary>The first of the ruler's scenes after 574 (Cao Cao).</summary>
    public const int FirstRulerScene = 5740209;

    /// <summary>
    /// The reward panel's key (035D: Honor 0, Gold 0) and, with <see cref="SettlementProtocol.ItemsKeySuffix"/>, its items' key (0360).
    /// </summary>
    public const string PanelKey = "574/panel";

    /// <summary>The key of the step 574 → 545 on 0360.</summary>
    public const string TransitionKey = "574/report";

    /// <summary>Hua Tuo's Journal, the panel's item.</summary>
    public const ushort HuaTuosJournal = 44;

    /// <summary>Quest 545, "Base Fundamentals", accepted by the report.</summary>
    public const ushort BasesQuest = 545;

    /// <summary>The ruler's scenes after 574: 5740209 + the same order as the A scenes of 573 (5730347 + n).</summary>
    private static readonly Dictionary<HouseRulerCatalog, int> RulerScenes = new()
    {
        [HouseRulerCatalog.CaoCao] = 5740209,
        [HouseRulerCatalog.LuBu] = 5740210,
        [HouseRulerCatalog.LiuBei] = 5740211,
        [HouseRulerCatalog.SunJian] = 5740212,
        [HouseRulerCatalog.SunQuan] = 5740213,
        [HouseRulerCatalog.DongZhuo] = 5740214,
        [HouseRulerCatalog.YuanShao] = 5740215,
        [HouseRulerCatalog.SunCe] = 5740216,
        [HouseRulerCatalog.MaChao] = 5740217,
        [HouseRulerCatalog.CaoPi] = 5740218,
    };

    private static readonly ConditionalWeakTable<GameSessionContext, Pending> States = new();

    /// <summary>The click's report waiting for its panel: the character, 574's attempt, whether 035D showed the windows.</summary>
    private sealed class Pending
    {
        public required int Character { get; init; }
        public required int Attempt { get; init; }
        public bool Shown;
    }

    /// <summary>The ruler's scene after 574 of <paramref name="force"/>; false for a force without a ruler.</summary>
    public static bool TryRulerScene(byte force, out int selector)
    {
        selector = 0;
        return HouseIntroductionRulers.TryGet(force, out var ruler) && RulerScenes.TryGetValue(ruler, out selector);
    }

    /// <summary>
    /// The scripts this way starts: 5740204, 5740205 and the ruler's scenes 5740209..5740218 (a 7605 leaves none outstanding).
    /// </summary>
    public static bool StartedHere(int? selector) => selector is ReportSelector or HouseSelector or >= FirstRulerScene and <= FirstRulerScene + 9;

    /// <summary>Whether the arrival in the Courtyard plays the ruler's scene after 574.</summary>
    public static bool Arrives(CharacterProgress? progress) => ScenarioTen.Active && Done(progress) is not null;

    private static ActiveQuest? Done(CharacterProgress? progress) => progress is { Stage: ScenarioStage.Flasks574 }
        ? progress.ActiveQuests.FirstOrDefault(quest => quest.QuestId == QuestBattleTable.Flasks.Task && quest.State == QuestState.Done)
        : null;

    /// <summary>The click on the Courtyard's Instructor (5740204) and its panel's 035D / 035B / 0360; false for anything else.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == (ushort)GameOpcode.NpcInteraction)
            return TryClick(session, packet, world, repository, out result);
        if (opcode is not (SettlementCodec.RewardPanel or SettlementCodec.Inventory or SettlementCodec.Decisions) ||
            !States.TryGetValue(session, out var pending) || pending.Character != session.CharacterId)
            return false;
        if (opcode == SettlementCodec.Decisions && pending.Shown)
        {
            // The step 574 → 545 first, then the items of the windows (a NoRoom of the Journal never holds 545 back).
            States.Remove(session);
            var step = Transition(session, repository, pending);
            var answered = SettlementProtocol.TryProcess(session, packet, repository, out result);
            ConsoleLog.Info($"Game[{session.ConnectionId}] 574 report (retail): 0360: {step}; the Journal by the windows' decision ('{PanelKey}{SettlementProtocol.ItemsKeySuffix}').");
            return answered;
        }
        if (!SettlementProtocol.TryProcess(session, packet, repository, out result))
            return false;
        if (opcode == SettlementCodec.RewardPanel)
        {
            if (session.OutstandingClientScript == ReportSelector)
                session.OutstandingClientScript = null;
            var refused = result.Frames.Count > 0 && result.Frames[0].Packets.Count > 0 && result.Frames[0].Packets[0].Length == 10;
            if (refused)
            {
                States.Remove(session);
                ConsoleLog.Warning($"Game[{session.ConnectionId}] 574 report (retail): 035D refused {{seq, -1}}: nothing recorded, the next click offers it again.");
            }
            else
                pending.Shown = true;
        }
        return true;
    }

    private static bool TryClick(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 10 || session.PendingSceneKey != 0)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var entity = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var scene = session.CurrentSceneKey;
        if (!CityCourtyard.TryGetCity(scene, out var city) || city.CourtyardKey != scene ||
            !CityNpcRoster.TryFind(session, scene, entity, out var npc) || npc.RoleCode != CityCourtyard.InstructorRole ||
            session.OutstandingClientScript is not null || session.ClickMenuOpen || session.PendingFarewellRemoval != 0 ||
            session.Lieutenants.FarewellEntityId != 0 || session.FirstBattle.Phase != FirstBattlePhase.None)
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out _) || courtyard.Key != scene ||
            ProgressOf(repository, session) is not { DojoEnrolled: true } progress || Done(progress) is not { } done)
            return false;
        CityNpcMenus.Forget(session);
        States.AddOrUpdate(session, new Pending { Character = character.Id, Attempt = done.Attempt });
        SettlementProtocol.Offer(session, new Settlement
        {
            RewardKey = PanelKey,
            QuestId = QuestBattleTable.Flasks.Task,
            Evaluation = done.Evaluation,
            Honor = 0,
            Gold = 0,
            Items = [new SettlementItem(HuaTuosJournal, 1)],
        });
        session.OutstandingClientScript = ReportSelector;
        session.StartedClientScripts.Add(ReportSelector);
        var packets = new List<byte[]> { GameWireCodec.BuildNpcInteractionCompletion(sequence, npc.EntityId) };
        if (CityNpcPopulation.TurnToward(session, scene, npc) is { } turn)
            packets.Add(turn);
        packets.Add(QuestRoomSession.BuildEntryStart(ReportSelector, npc.EntityId));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): 574 Done (grade {done.Evaluation}) -> 7602 {ReportSelector}, the reward panel " +
            $"offered (quest 574, Honor 0, Gold 0, Hua Tuo's Journal x1).");
        result = GameProtocolResult.Aggregate([.. packets]);
        return true;
    }

    /// <summary>The one save of 0360.</summary>
    private static string Transition(GameSessionContext session, IGameRepository repository, Pending pending)
    {
        if (QuestProgressStore.Of(repository) is not { } quests || repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character)
            return "not recorded (no quest records)";
        try
        {
            var at = DateTimeOffset.UtcNow;
            var outcome = quests.TryHandIn(CharacterProgressIdentity.Of(character), QuestBattleTable.Flasks.Task, pending.Attempt, at, TransitionKey,
                new RewardGrant { AcceptQuest = BasesQuest, QuestAcceptedAt = at, Stage = ScenarioStage.Base545 }).Outcome;
            return outcome == QuestChangeOutcome.Applied
                ? $"574 attempt {pending.Attempt} completed, quest {BasesQuest} accepted, Stage Base545"
                : $"574 attempt {pending.Attempt} not handed in ({outcome})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"not recorded (the storage failed, {exception.GetType().Name}); the next click offers the report again";
        }
    }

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
}
