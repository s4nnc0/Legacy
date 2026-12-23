using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class BasesReport
{
    /// <summary>The Instructor's report of 545 for a character without the Musou Board (command 45, the reward panel).</summary>
    public const int ReportSelector = 5450207;

    /// <summary>The same report for a character that holds the Musou Board already (no board lines).</summary>
    public const int HeldReportSelector = 5450208;

    /// <summary>The House's line after 545's report (S2C 035F).</summary>
    public const int HouseSelector = 5450205;

    /// <summary>
    /// The reward panel's key (035D: Honor 0, Gold 0) and, with <see cref="SettlementProtocol.ItemsKeySuffix"/>, its items' key (0360).
    /// </summary>
    public const string PanelKey = "545/panel";

    /// <summary>The key of the step 545 → 546's way on 0360.</summary>
    public const string TransitionKey = "545/report";

    /// <summary>Hua Tuo's Journal, the panel's item.</summary>
    public const ushort HuaTuosJournal = 44;

    /// <summary>
    /// The ruler's scenes after 545 under scenario 10 (5450210 + the ruler's place among the A scenes; the other rulers' scenes are not
    /// this scenario's).
    /// </summary>
    private static readonly Dictionary<HouseRulerCatalog, int> RulerScenes = new()
    {
        [HouseRulerCatalog.CaoCao] = 5450210,
        [HouseRulerCatalog.LiuBei] = 5450212,
        [HouseRulerCatalog.SunCe] = 5450217,
    };

    private static readonly ConditionalWeakTable<GameSessionContext, Pending> States = new();

    /// <summary>The click's report waiting for its panel: the character, 545's attempt, whether 035D showed the windows.</summary>
    private sealed class Pending
    {
        public required int Character { get; init; }
        public required int Attempt { get; init; }
        public bool Shown;
    }

    /// <summary>The ruler's scene after 545 of <paramref name="force"/>; false for a force without one.</summary>
    public static bool TryRulerScene(byte force, out int selector)
    {
        selector = 0;
        return HouseIntroductionRulers.TryGet(force, out var ruler) && RulerScenes.TryGetValue(ruler, out selector);
    }

    /// <summary>The scripts this way starts: 5450205, 5450207, 5450208 and the ruler's scenes (a 7605 leaves none outstanding).</summary>
    public static bool StartedHere(int? selector) => selector is ReportSelector or HeldReportSelector or HouseSelector ||
        selector is { } value && RulerScenes.ContainsValue(value);

    /// <summary>Whether the arrival in the Courtyard plays the ruler's scene after 545.</summary>
    public static bool Arrives(CharacterProgress? progress) => ScenarioTen.Active && Done(progress) is not null;

    private static ActiveQuest? Done(CharacterProgress? progress) => progress is { Stage: ScenarioStage.Base545 }
        ? progress.ActiveQuests.FirstOrDefault(quest => quest.QuestId == QuestBattleTable.Bases.Task && quest.State == QuestState.Done)
        : null;

    /// <summary>
    /// The click on the Courtyard's Instructor (5450207 / 5450208) and its panel's 035D / 035B / 0360; false for anything else.
    /// </summary>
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
            // The step first, then the items of the windows (a NoRoom of the Journal never holds it back).
            States.Remove(session);
            var step = Transition(session, repository, pending);
            var answered = SettlementProtocol.TryProcess(session, packet, repository, out result);
            ConsoleLog.Info($"Game[{session.ConnectionId}] 545 report (retail): 0360: {step}; the Journal by the windows' decision ('{PanelKey}{SettlementProtocol.ItemsKeySuffix}').");
            return answered;
        }
        if (!SettlementProtocol.TryProcess(session, packet, repository, out result))
            return false;
        if (opcode == SettlementCodec.RewardPanel)
        {
            if (session.OutstandingClientScript is ReportSelector or HeldReportSelector)
                session.OutstandingClientScript = null;
            var refused = result.Frames.Count > 0 && result.Frames[0].Packets.Count > 0 && result.Frames[0].Packets[0].Length == 10;
            if (refused)
            {
                States.Remove(session);
                ConsoleLog.Warning($"Game[{session.ConnectionId}] 545 report (retail): 035D refused {{seq, -1}}: nothing recorded, the next click offers it again.");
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
            QuestId = QuestBattleTable.Bases.Task,
            Evaluation = done.Evaluation,
            Honor = 0,
            Gold = 0,
            Items = [new SettlementItem(HuaTuosJournal, 1)],
        });
        var selector = progress.MusouBoard.Held ? HeldReportSelector : ReportSelector;
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        var packets = new List<byte[]> { GameWireCodec.BuildNpcInteractionCompletion(sequence, npc.EntityId) };
        if (CityNpcPopulation.TurnToward(session, scene, npc) is { } turn)
            packets.Add(turn);
        packets.Add(QuestRoomSession.BuildEntryStart(selector, npc.EntityId));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): 545 Done (grade {done.Evaluation}) -> 7602 {selector} " +
            $"({(progress.MusouBoard.Held ? "the board held already" : "the Musou Board")}), the reward panel offered (quest 545, Honor 0, Gold 0, Hua Tuo's Journal x1).");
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
            var outcome = quests.TryHandIn(CharacterProgressIdentity.Of(character), QuestBattleTable.Bases.Task, pending.Attempt, DateTimeOffset.UtcNow,
                TransitionKey, new RewardGrant { MusouBoardHeld = true, Stage = ScenarioStage.Items546 }).Outcome;
            return outcome == QuestChangeOutcome.Applied
                ? $"545 attempt {pending.Attempt} completed, the Musou Board held, Stage Items546"
                : $"545 attempt {pending.Attempt} not handed in ({outcome})";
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
