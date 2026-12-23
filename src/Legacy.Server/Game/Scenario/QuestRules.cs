using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>Which quest a giver offers and when, under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
public static class QuestRules
{
    /// <summary>The most quests a character holds.</summary>
    public const int MaximumActive = CharacterProgress.MaximumActiveQuests;

    /// <summary>The most rows of the list 191 / 294.</summary>
    public const int MaximumListRows = 53;

    /// <summary>The Quest Evaluation S (event 22 command 33, letters 2..7 = E..S).</summary>
    public const byte EvaluationS = 7;

    // Givers by their index of text table 32 (header command 25).
    public const int Blacksmith = 15, Tailor = 16, Merchant = 17, AntiqueDealer = 19, Marshal = 21, Clerk = 22, BarManager = 23,
        General = 563, Instructor = 965, Barkeep = 1284, Proctor = 1419, Preceptor = 1420;

    public static readonly IReadOnlyDictionary<ushort, int> RetailOffered = new Dictionary<ushort, int>
    {
        [32] = BarManager, [59] = BarManager,
        [190] = BarManager, [110] = BarManager, [119] = BarManager, [129] = BarManager, [103] = BarManager, [192] = BarManager,
        [67] = BarManager, [65] = BarManager, [2] = BarManager, [68] = BarManager, [31] = BarManager, [141] = BarManager,
        [122] = BarManager, [121] = BarManager, [39] = BarManager, [123] = BarManager, [100] = BarManager, [154] = BarManager,
        [77] = BarManager, [71] = BarManager, [24] = BarManager, [64] = BarManager, [66] = BarManager, [132] = BarManager,
        [38] = BarManager, [74] = BarManager, [6] = BarManager,
        [157] = BarManager, [87] = BarManager, [16] = BarManager, [112] = BarManager, [193] = BarManager, [70] = BarManager,
        [109] = BarManager, [166] = BarManager, [118] = BarManager, [151] = BarManager,
        [1] = Blacksmith, [116] = Blacksmith,
        [7] = Merchant, [155] = Merchant,
        [20] = AntiqueDealer, [84] = AntiqueDealer,
        [23] = Tailor, [162] = Tailor,
        [107] = Marshal, [144] = Marshal, [11] = Marshal,
        [167] = Clerk,
        [5] = General, [9] = General, [18] = General, [29] = General, [30] = General,
    };

    /// <summary>The quests given once: never offered again after their first hand-in.</summary>
    public static readonly IReadOnlySet<ushort> Once = new HashSet<ushort> { 574, 545, 69, 178, 4 };

    /// <summary>
    /// Quests that have an offer script and are still never offered by a list or a Quest row: 75, 81, 430; with the 49 quests without an
    /// offer script and every id without a header.
    /// </summary>
    public static readonly IReadOnlySet<ushort> NeverOffered = new HashSet<ushort> { 75, 81, 430 };

    private static volatile HashSet<int> s_grades = [0];
    private static readonly object GradesGate = new();

    /// <summary>The grades a new character is offered: E only, the scope of the scenario (not a retail rule).</summary>
    public static IReadOnlySet<int> LiveGrades => s_grades;

    /// <summary>A shorter repeat timer for a test, in place of the retail hours (null: the retail hours).</summary>
    public static TimeSpan? RepeatOverride { get; set; }

    /// <summary>
    /// The retail repeat timer of a grade: E 30 h, D 60 h, C 90 h, B 120 h, A 150 h; null for S ("New Scenario": not within one).
    /// </summary>
    public static TimeSpan? RetailRepeat(int grade) => grade switch
    {
        0 => TimeSpan.FromHours(30),
        1 => TimeSpan.FromHours(60),
        2 => TimeSpan.FromHours(90),
        3 => TimeSpan.FromHours(120),
        4 => TimeSpan.FromHours(150),
        _ => null,
    };

    public static TimeSpan? Repeat(QuestDefinition quest) =>
        RetailRepeat(quest.Grade) is null ? null : RepeatOverride ?? RetailRepeat(quest.Grade);

    /// <summary>The kind of the Quest row of an NPC's menu (its menu key).</summary>
    public static ushort RowKind(ushort menuKey) => s_kindsHook.TryGetValue(menuKey, out var kind) ? kind : RetailRowKind(menuKey);

    private static ushort RetailRowKind(ushort menuKey) => menuKey switch
    {
        CityMarketServices.BlacksmithRole or CityMarketServices.TailorRole or CityMarketServices.MerchantRole or
            CityMarketServices.AntiquesDealerRole or CityNpcRoster.BarManagerRole or CityNpcRoster.BarkeepRole => CityNpcMenus.QuestList,
        MarshalRole => CityNpcMenus.QuestList,
        // testing.progression retail: the Instructor's Quest row is the list 191 (CourtyardQuests.cs).
        CityCourtyard.InstructorRole when Configuration.ProgressionRules.Retail => CityNpcMenus.QuestList,
        CityCourtyard.InstructorRole or CityCourtyard.ProctorRole or CityCourtyard.PreceptorRole or
            CityNpcMenus.OfficeGeneral => CityNpcMenus.Quest,
        // The Clerk's third row (CityNpcMenus.RowsFor under retail) is the list 191.
        CityNpcRoster.ClerkRole => CityNpcMenus.QuestList,
        _ => 0,
    };

    /// <summary>The Marshal's role (his menu Melee / Campaign / Quest).</summary>
    public const ushort MarshalRole = 7;

    private static volatile Dictionary<ushort, ushort> s_kindsHook = [];
    private static readonly object KindsGate = new();

    /// <summary>The giver (index of text table 32) an NPC stands for by its menu key; −1 for none.</summary>
    public static int GiverOf(ushort menuKey) => menuKey switch
    {
        CityMarketServices.BlacksmithRole => Blacksmith,
        CityMarketServices.TailorRole => Tailor,
        CityMarketServices.MerchantRole => Merchant,
        CityMarketServices.AntiquesDealerRole => AntiqueDealer,
        MarshalRole => Marshal,
        CityNpcRoster.BarManagerRole => BarManager,
        CityNpcRoster.BarkeepRole => Barkeep,
        CityNpcRoster.ClerkRole => Clerk,
        CityCourtyard.InstructorRole => Instructor,
        CityCourtyard.ProctorRole => Proctor,
        CityCourtyard.PreceptorRole => Preceptor,
        CityNpcMenus.OfficeGeneral => General,
        _ => -1,
    };

    /// <summary>Whether the quest belongs to the giver: its header names that giver.</summary>
    public static bool GivenBy(QuestDefinition quest, int giver) => giver >= 0 && quest.Giver == QuestCatalog.GiverHandle(giver);

    /// <summary>Whether a quest is within the engine of the lists.</summary>
    public static bool InScope(QuestDefinition quest) =>
        RetailOffered.TryGetValue(quest.Id, out var giver) && GivenBy(quest, giver) && quest.Players == 0 && quest.ClerkQuest &&
        quest.Continuation is not null && !NeverOffered.Contains(quest.Id);

    /// <summary>The history entry of a quest, or null.</summary>
    public static QuestHistoryEntry? HistoryOf(CharacterProgress progress, ushort quest) =>
        progress.QuestHistory.FirstOrDefault(entry => entry.QuestId == quest);

    /// <summary>Whether a quest given once was handed in.</summary>
    public static bool Spent(CharacterProgress progress, ushort quest) =>
        Once.Contains(quest) && HistoryOf(progress, quest) is { Completions: > 0 };

    /// <summary>Whether the quest's repeat timer runs at <paramref name="now"/> (an S quest's never ends once started).</summary>
    public static bool Waiting(CharacterProgress progress, QuestDefinition quest, DateTimeOffset now)
    {
        // testing.progression retail: a Courtyard quest is repeated without a wait, after a hand-in and after an Abandon
        // (CourtyardQuests.cs).
        if (Configuration.ProgressionRules.Retail && CourtyardQuests.NoWait(quest.Id)) return false;
        if (HistoryOf(progress, quest.Id) is not { } entry || (entry.RepeatFrom ?? entry.LastReportedAt) is not { } start)
            return false;
        return Repeat(quest) is not { } wait || now < start + wait;
    }

    /// <summary>Whether <paramref name="quest"/> may be offered to the character now.</summary>
    public static bool Offerable(CharacterProgress progress, QuestDefinition quest, DateTimeOffset now) =>
        // testing.progression retail: a Courtyard quest of the Instructor by its own rule (CourtyardQuests.cs).
        Configuration.ProgressionRules.Retail && CourtyardQuests.TryGet(quest.Id, out _) ? CourtyardQuests.Offerable(progress, quest, now) :
        // testing.progression retail: a city quest's battle (CityQuestBattles.cs) is offered from the Stage Dojo on (after 546).
        !(Configuration.ProgressionRules.Retail && CityQuestBattles.TryGet(quest.Id, out _) && progress.Stage < ScenarioStage.Dojo) &&
        InScope(quest) && LiveGrades.Contains(quest.Grade) && QuestRooms.IsOpen(quest.Id) &&
        progress.ActiveQuests.All(active => active.QuestId != quest.Id) && !Spent(progress, quest.Id) && !Waiting(progress, quest, now);

    /// <summary>The row's history byte D: only the bits a hand-in set, never one without "Experience".</summary>
    public static byte HistoryByte(CharacterProgress progress, ushort quest) =>
        HistoryOf(progress, quest) is { } entry && entry.Flags.HasFlag(QuestHistoryFlags.Experience)
            ? (byte)((byte)entry.Flags & 7)
            : (byte)0;
}

/// <summary>The quests whose QUEST room and battle the server holds (the battle of a quest registers it).</summary>
public static class QuestRooms
{
    private static volatile HashSet<ushort> s_open = [];
    private static readonly object Gate = new();

    public static bool IsOpen(ushort quest) =>
        // testing.progression retail: the city quests whose battle the server holds.
        Configuration.ProgressionRules.Retail && CityQuestBattles.TryGet(quest, out _) || s_open.Contains(quest);

    /// <summary>Registers <paramref name="quests"/> until the returned scope is disposed.</summary>
    public static IDisposable Open(params ushort[] quests)
    {
        lock (Gate)
        {
            var before = s_open;
            s_open = [.. before, .. quests];
            return new Scope(before);
        }
    }

    private sealed class Scope(HashSet<ushort> before) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                lock (Gate)
                    s_open = before;
        }
    }
}

/// <summary>A reward under retail never takes the character back.</summary>
public static class ProgressForward
{
    public static CharacterProgress Apply(CharacterProgress before, CharacterProgress after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return after with
        {
            Stage = after.Stage < before.Stage ? before.Stage : after.Stage,
            Status = Math.Max(after.Status, before.Status),
        };
    }
}
