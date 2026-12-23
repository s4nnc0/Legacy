using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The quests the Courtyard's Instructor gives and starts himself under <see cref="Configuration.ProgressionTestingRule.Retail"/>: their
/// row in the Instructor's list 191, the offer, the battle of their QUEST room and their hand-in.
/// </summary>
public static class CourtyardQuests
{
    /// <summary>
    /// A Courtyard quest: its battle, its giver, the values of its Continue / Abandon script and its hand-ins with the reward of S.
    /// </summary>
    public sealed record Quest(QuestBattleTable.Row Row, int Giver, int ContinueValue, int AbandonValue, int RewardScript, int CompletedScript,
        IReadOnlyList<SettlementItem> RewardOfS)
    {
        /// <summary>The quest (the task of the battle).</summary>
        public ushort Id => Row.Task;

        /// <summary>The offer script (the battle row's entry script) and its Yes value (the row's entry value).</summary>
        public int OfferScript => Row.EntryScript;

        public int YesValue => Row.EntryValue;
    }

    /// <summary>Herbal Tea, the S reward of the TNG base quests.</summary>
    public const ushort HerbalTea = 69;

    public const ushort OfficerBasesTexts = 369, OfficerBasesTextCount = 36;

    public const ushort OfficerBasesInstructorName = 3;

    /// <summary>168 TNG: Officer Bases.</summary>
    public static readonly Quest OfficerBases = new(
        new QuestBattleTable.Row(168, 2, 8 * 60, OfficerBasesTexts, OfficerBasesTextCount, OfficerBasesInstructorName, 1680102, 2, 0,
            ScenarioStage.Dojo, 0),
        QuestRules.Instructor, ContinueValue: 1, AbandonValue: 2, RewardScript: 1680204, CompletedScript: 1680203,
        RewardOfS: [new SettlementItem(HerbalTea, 1)]);

    /// <summary>
    /// A TNG base quest of the Instructor (header xx0199), the same machine as 168: the offer xx0102 (Yes → 2 with 48, No → 1), Continue /
    /// Abandon xx0202 (1 with 48 / 2), the hand-in xx0204 (command 45) for S and xx0203 for every other success.
    /// </summary>
    private static Quest Tng(ushort task) => new(
        new QuestBattleTable.Row(task, 2, 8 * 60, (ushort)(33 + 2 * task), OfficerBasesTextCount, OfficerBasesInstructorName, task * 10_000 + 102, 2, 0,
            ScenarioStage.Dojo, 0),
        QuestRules.Instructor, ContinueValue: 1, AbandonValue: 2, RewardScript: task * 10_000 + 204, CompletedScript: task * 10_000 + 203,
        RewardOfS: [new SettlementItem(HerbalTea, 1)]);

    /// <summary>169 TNG: Captain Bases: two captain bases, each taken by its four captains.</summary>
    public static readonly Quest CaptainBases = Tng(169);

    /// <summary>170 TNG: Infantry Bases: two infantry bases, each taken by 100 of its troops.</summary>
    public static readonly Quest InfantryBases = Tng(170);

    /// <summary>172 TNG: The Supply Base: one supply base, taken by its two officers.</summary>
    public static readonly Quest SupplyBase = Tng(172);

    /// <summary>174 TNG: Tank Bases: two tank bases, each taken by its four Juggernauts.</summary>
    public static readonly Quest TankBases = Tng(174);

    /// <summary>
    /// 171 TNG: Tower Bases: two tower bases, each taken by its four towers (kind 14 structures: C2S event 19, S2C event 3 / 46,
    /// Battle/Scenario/QuestMissionRuntime.CourtyardTowers.cs).
    /// </summary>
    public static readonly Quest TowerBases = Tng(171);

    public static IReadOnlyList<Quest> All { get; } = [CaptainBases, InfantryBases, OfficerBases, TankBases, SupplyBase, TowerBases];

    /// <summary>
    /// Whether the battle of <paramref name="quest"/> can be staged: a battle with a tower base needs the client's structure slots of its
    /// CAPF entry; every other true.
    /// </summary>
    public static bool Playable(ushort quest) => Battle.Scenario.CourtyardTowers.Playable(quest);

    /// <summary>The Courtyard quest <paramref name="quest"/> under retail.</summary>
    public static bool TryGet(int quest, out Quest row)
    {
        row = Configuration.ProgressionRules.Retail ? All.FirstOrDefault(item => item.Id == quest)! : null!;
        return row is not null;
    }

    /// <summary>The Courtyard quest whose battle row is <paramref name="battle"/> (the same instance) under retail.</summary>
    public static bool TryOf(QuestBattleTable.Row battle, out Quest row)
    {
        row = Configuration.ProgressionRules.Retail ? All.FirstOrDefault(item => ReferenceEquals(item.Row, battle))! : null!;
        return row is not null;
    }

    /// <summary>Whether <paramref name="quest"/> is a Courtyard quest of the list engine: its row here and its header's giver.</summary>
    public static bool InScope(QuestDefinition quest) =>
        quest is not null && TryGet(quest.Id, out var row) && QuestRules.GivenBy(quest, row.Giver) && quest.Players == 0;

    /// <summary>The Stages that see the Instructor's Courtyard quests: Dojo and Graduated (after 546).</summary>
    public static bool Reached(CharacterProgress progress) => progress.Stage is ScenarioStage.Dojo or ScenarioStage.Graduated;

    /// <summary>
    /// Whether <paramref name="quest"/> may be offered now: in scope, of a grade the scenario offers, from the Dojo on, not active.
    /// </summary>
    public static bool Offerable(CharacterProgress progress, QuestDefinition quest, DateTimeOffset now) =>
        InScope(quest) && Reached(progress) && QuestRules.LiveGrades.Contains(quest.Grade) &&
        progress.ActiveQuests.All(active => active.QuestId != quest.Id) && !QuestRules.Spent(progress, quest.Id) &&
        // The engine's timer rule as for every quest; a Courtyard quest is in its "no wait" set (QuestRules.Waiting checks it first).
        !QuestRules.Waiting(progress, quest, now) &&
        // A battle of tower bases only with its towers where the client builds them (171: CAPF 338).
        Playable(quest.Id);

    /// <summary>Whether <paramref name="quest"/> is repeated without a wait (no timer after a hand-in or an Abandon).</summary>
    public static bool NoWait(ushort quest) => TryGet(quest, out _);

    /// <summary>
    /// The script of an active Courtyard quest: Continue / Abandon while Accepted, the hand-in by the grade once Done (S the panel's, any
    /// other the one without a panel).
    /// </summary>
    public static int? ScriptOf(ActiveQuest active)
    {
        if (active is null || !TryGet(active.QuestId, out var row) || !QuestCatalog.TryGet(active.QuestId, out var quest))
            return null;
        return active.State switch
        {
            QuestState.Accepted => quest.Continuation?.Selector,
            QuestState.Done => active.Evaluation == QuestRules.EvaluationS ? row.RewardScript : row.CompletedScript,
            _ => null,
        };
    }

    public static bool IsCompletedScript(ActiveQuest active, int script) =>
        active is { State: QuestState.Done } && TryGet(active.QuestId, out var row) && script == row.CompletedScript;

    public static Settlement SettlementOf(Quest row, ActiveQuest active, string key) => new()
    {
        RewardKey = key, QuestId = active.QuestId, Evaluation = active.Evaluation, Honor = 0, Gold = 0,
        Items = active.Evaluation == QuestRules.EvaluationS ? row.RewardOfS : [],
    };
}
