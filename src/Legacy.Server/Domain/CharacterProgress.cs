using System.Text.Json.Serialization;

namespace Legacy.Server.Domain;

/// <summary>The character a progress record belongs to: its account, id and creation time.</summary>
public readonly record struct CharacterProgressIdentity(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt)
{
    public static CharacterProgressIdentity Of(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return new(character.AccountId, character.Id, character.CreatedAt);
    }
}

/// <summary>The steps of a new character's way, in their order (written by name in the storage).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScenarioStage>))]
public enum ScenarioStage
{
    /// <summary>In the House with Zuo Ci (script 5730184).</summary>
    HouseIntro,

    /// <summary>Quest 573, the First Battle.</summary>
    FirstBattle,

    /// <summary>The report to the Instructor after the First Battle (scripts 5730206 / 5730207).</summary>
    Report573,

    /// <summary>In the Courtyard of the Musou Dojo.</summary>
    Courtyard,

    /// <summary>Quest 574, Upgrading with Flasks.</summary>
    Flasks574,

    Base545,

    /// <summary>Quest 546, Obtaining Items.</summary>
    Items546,

    /// <summary>Enrolled in the Dojo, before the rank of Guard.</summary>
    Dojo,

    /// <summary>Past the Dojo.</summary>
    Graduated,
}

/// <summary>One domestic skill as the client keeps it.</summary>
public sealed record DomesticSkill(byte Level, ushort Experience, sbyte Bonus);

/// <summary>A quest's state while it is one of the character's active quests.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuestState>))]
public enum QuestState
{
    Accepted,
    Executing,
    Done,
    Failed,
}

/// <summary>An active quest: its id, when it was accepted, its state, its evaluation once done, and the attempt's serial.</summary>
public sealed record ActiveQuest(ushort QuestId, DateTimeOffset AcceptedAt, QuestState State, byte Evaluation, int Attempt)
{
    /// <summary>
    /// The quest row's "Client" (+8 u16 of the 12-byte row, E of 0A0B 180): the general who gave a general's quest, as the text handle
    /// 24:(188 + E).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort Client { get; init; }
}

/// <summary>What the quest history slot 0x242A shows of a quest.</summary>
[Flags]
public enum QuestHistoryFlags : byte
{
    None = 0,
    Experience = 1,
    Cooperation = 2,
    HadS = 4,
}

/// <summary>A quest the character finished: its flags, the last report (the repeat timer starts there) and how often.</summary>
public sealed record QuestHistoryEntry(ushort QuestId, QuestHistoryFlags Flags, DateTimeOffset? LastReportedAt, int Completions)
{
    /// <summary>When the quest's repeat timer started: its last hand-in with a reward or its last Abandon; null: none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RepeatFrom { get; init; }
}

/// <summary>The Musou Board: held or not, its stamps (0..30), the last stamp, the full boards and the gifts taken.</summary>
public sealed record MusouBoardState(bool Held, byte Stamps, DateTimeOffset? LastStampAt, int FullBoards, int RewardsTaken)
{
    public static MusouBoardState None { get; } = new(false, 0, null, 0, 0);
}

/// <summary>
/// A character's progression, kept beside the character (its gold, Legacy Points, items and weapons stay where they are).
/// </summary>
public sealed record CharacterProgress
{
    /// <summary>The domestic skills the 03:12 record carries.</summary>
    public const int DomesticSkills = 5;

    /// <summary>The Execute Quest list 110F carries at most five rows.</summary>
    public const int MaximumActiveQuests = 5;

    /// <summary>The client's quest cache holds 1000 quests, indexed by quest id − 1.</summary>
    public const int MaximumQuestId = 1000;

    /// <summary>The highest Status, text 24:150 (21 ranks from 24:130).</summary>
    public const int MaximumStatus = 20;

    /// <summary>The reward keys a record keeps: a reward whose key is among them is not given again.</summary>
    public const int RewardKeysKept = 64;

    /// <summary>The longest reward key.</summary>
    public const int MaximumRewardKeyLength = 128;

    private static readonly IReadOnlyList<DomesticSkill> StartingDomestic =
        Array.AsReadOnly(Enumerable.Repeat(new DomesticSkill(0, 0, 0), DomesticSkills).ToArray());

    public int AccountId { get; init; }

    public int CharacterId { get; init; }

    public DateTimeOffset CharacterCreatedAt { get; init; }

    public uint Honor { get; init; }

    public byte Status { get; init; }

    public byte StatusTitle { get; init; }

    public byte Officer { get; init; }

    public ushort Fame { get; init; }

    /// <summary>Commerce, Distribution, Military, Technology, Peace.</summary>
    public IReadOnlyList<DomesticSkill> Domestic { get; init; } = StartingDomestic;

    public ScenarioStage Stage { get; init; }

    /// <summary>The First Battle's evaluation as the battle gave it; 0 before the battle.</summary>
    public byte FirstBattleEvaluation { get; init; }

    public bool DojoEnrolled { get; init; }

    public MusouBoardState MusouBoard { get; init; } = MusouBoardState.None;

    /// <summary>At most <see cref="MaximumActiveQuests"/>.</summary>
    public IReadOnlyList<ActiveQuest> ActiveQuests { get; init; } = [];

    /// <summary>At most one entry a quest, <see cref="MaximumQuestId"/> quests.</summary>
    public IReadOnlyList<QuestHistoryEntry> QuestHistory { get; init; } = [];

    /// <summary>The serial of the last quest attempt (each accepted quest takes the next).</summary>
    public int QuestAttempts { get; init; }

    public ushort Payday { get; init; }

    public DateTimeOffset? LastStipendAt { get; init; }

    /// <summary>The keys of the last rewards given, oldest first, at most <see cref="RewardKeysKept"/>.</summary>
    public IReadOnlyList<string> AppliedRewardKeys { get; init; } = [];

    /// <summary>The most kinds of Old Coins the client's shelf holds (S2C 035B, 24 × {u16 id, u8 count}).</summary>
    public const int OldCoinKinds = 24;

    /// <summary>The most of one coin.</summary>
    public const int OldCoinLimit = 255;

    /// <summary>
    /// The First Battle's K.O.s as its end gave them (the QUEST Results row +49, written again in the House report's row of 035A wire 39);
    /// 0 before the battle.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort FirstBattleKnockouts { get; init; }

    /// <summary>
    /// Whether the House report of the First Battle (class C task 160: 035A … 035F) was confirmed by its C2S 035F; until then the own 03:0F
    /// carries field 16 = 1 at every House entry.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FirstBattleReportSettled { get; init; }

    /// <summary>The Old Coins the character holds (Main Commands ▸ Old Coins; the snapshot of every S2C 035B); null: none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OldCoinStack>? OldCoins { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<QuestBattleRecord>? QuestBattles { get; init; }

    /// <summary>
    /// testing.progression retail: the gear pieces the character owns, the worn ones among them: task 144, Main Commands ▸ Gear and the
    /// Wardrobe of S2C 035B list these; null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OwnedGearPiece>? OwnedGear { get; init; }

    /// <summary>testing.progression retail: quest 546's way (<see cref="ItemsLessonState"/>); None for every record before it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ItemsLessonState ItemsLesson { get; init; }

    [JsonIgnore]
    public CharacterProgressIdentity Identity => new(AccountId, CharacterId, CharacterCreatedAt);

    /// <summary>A new character's sheet: Honor 0 and Status 0 (Recruit, text 24:130), Officer 0.</summary>
    public static CharacterProgress Starting(CharacterProgressIdentity identity) => new()
    {
        AccountId = identity.AccountId,
        CharacterId = identity.CharacterId,
        CharacterCreatedAt = identity.CharacterCreatedAt,
    };
}

/// <summary>One kind of Old Coin and how many (1..255).</summary>
public sealed record OldCoinStack(ushort CoinId, int Count);

/// <summary>An item a reward gives, with the most of it the character may hold (the caller's stack rule).</summary>
public sealed record RewardItem(ushort ItemId, int Quantity, int StackMaximum);

/// <summary>What one reward gives, all or nothing.</summary>
public sealed record RewardGrant
{
    public long HonorDelta { get; init; }

    public long GoldDelta { get; init; }

    public IReadOnlyList<RewardItem> Items { get; init; } = [];

    /// <summary>The item kinds the character may hold; needed when the reward gives items.</summary>
    public int ItemTypeCapacity { get; init; }

    public int FameDelta { get; init; }

    public byte? Status { get; init; }

    public byte? StatusTitle { get; init; }

    public byte? Officer { get; init; }

    /// <summary>
    /// The First Battle's evaluation it records (<see cref="CharacterProgress.FirstBattleEvaluation"/>): 0 or a letter 2..7, the value of
    /// event 22 command 33; null: unchanged.
    /// </summary>
    public byte? FirstBattleEvaluation { get; init; }

    /// <summary>The step of the character's way it sets (<see cref="CharacterProgress.Stage"/>); null: unchanged.</summary>
    public ScenarioStage? Stage { get; init; }

    /// <summary>The First Battle's K.O.s it records (<see cref="CharacterProgress.FirstBattleKnockouts"/>); null: unchanged.</summary>
    public ushort? FirstBattleKnockouts { get; init; }

    /// <summary>
    /// Whether the House report of the First Battle is confirmed (<see cref="CharacterProgress.FirstBattleReportSettled"/>); null:
    /// unchanged.
    /// </summary>
    public bool? FirstBattleReportSettled { get; init; }

    /// <summary>The Old Coins it adds to the shelf, each kind once.</summary>
    public IReadOnlyList<OldCoinStack> OldCoins { get; init; } = [];

    /// <summary>
    /// True: the character is enrolled in the Musou Dojo (<see cref="CharacterProgress.DojoEnrolled"/>); null: unchanged (a reward never
    /// takes it).
    /// </summary>
    public bool? DojoEnrolled { get; init; }

    /// <summary>
    /// True: the character holds the Musou Board (<see cref="MusouBoardState.Held"/>); a board held already keeps its stamps, full boards
    /// and gifts.
    /// </summary>
    public bool? MusouBoardHeld { get; init; }

    /// <summary>A quest the reward accepts in the same save: a quest not active takes the next attempt serial.</summary>
    public ushort? AcceptQuest { get; init; }

    /// <summary>When <see cref="AcceptQuest"/> is accepted.</summary>
    public DateTimeOffset? QuestAcceptedAt { get; init; }

    /// <summary>
    /// The personal domestic gains (Commerce, Distribution, Military, Technology, Peace) a quest's hand-in adds under retail
    /// (<see cref="Game.Scenario.DomesticGains"/>): five values, or none (nothing).
    /// </summary>
    public IReadOnlyList<byte> DomesticGains { get; init; } = [];

    /// <summary>Throws <see cref="ArgumentException"/> for a grant no reward can be.</summary>
    public void Check()
    {
        ArgumentNullException.ThrowIfNull(OldCoins);
        if (OldCoins.Any(coin => coin is null || coin.CoinId is 0 or > CharacterProgress.OldCoinKinds || coin.Count is <= 0 or > CharacterProgress.OldCoinLimit) ||
            OldCoins.Select(coin => coin.CoinId).Distinct().Count() != OldCoins.Count)
            throw new ArgumentException($"Every Old Coin of a reward is one id 1..{CharacterProgress.OldCoinKinds} once with a count.", nameof(OldCoins));
        if (FirstBattleEvaluation is { } evaluation && evaluation is not (0 or (>= 2 and <= 7)))
            throw new ArgumentOutOfRangeException(nameof(FirstBattleEvaluation), "The First Battle's evaluation is 0 or one of the letters 2..7.");
        if (GoldDelta < 0)
            throw new ArgumentOutOfRangeException(nameof(GoldDelta), "A reward gives gold; it takes none.");
        if (FameDelta < 0)
            throw new ArgumentOutOfRangeException(nameof(FameDelta), "A reward gives Fame; it takes none.");
        if (Status > CharacterProgress.MaximumStatus)
            throw new ArgumentOutOfRangeException(nameof(Status), $"The Status is 0..{CharacterProgress.MaximumStatus}.");
        ArgumentNullException.ThrowIfNull(Items);
        if (Items.Any(item => item is null || item.ItemId == 0 || item.Quantity <= 0 || item.StackMaximum <= 0) ||
            Items.Select(item => item.ItemId).Distinct().Count() != Items.Count)
            throw new ArgumentException("Every reward item names one item once, a quantity and a stack maximum.", nameof(Items));
        if (Items.Count > 0 && ItemTypeCapacity <= 0)
            throw new ArgumentException("A reward with items needs the item-type capacity.", nameof(ItemTypeCapacity));
        if (DojoEnrolled == false || MusouBoardHeld == false)
            throw new ArgumentException("A reward enrolls in the Dojo and gives the Musou Board; it takes neither.");
        if (AcceptQuest is { } quest && (quest is 0 or > CharacterProgress.MaximumQuestId || QuestAcceptedAt is null))
            throw new ArgumentOutOfRangeException(nameof(AcceptQuest), $"A quest a reward accepts is 1..{CharacterProgress.MaximumQuestId}, with its time.");
        if (DomesticGains is null || DomesticGains.Count is not (0 or CharacterProgress.DomesticSkills))
            throw new ArgumentException($"The domestic gains of a reward are none or {CharacterProgress.DomesticSkills} values.", nameof(DomesticGains));
    }
}

public enum RewardOutcome
{
    Applied,

    /// <summary>The reward's key is among the record's applied keys: nothing changed.</summary>
    AlreadyApplied,

    UnknownCharacter,

    /// <summary>The gold would pass <see cref="CharacterEconomy.MaximumGold"/>: nothing changed.</summary>
    GoldLimit,

    /// <summary>
    /// An item would pass its stack maximum or the item-type capacity, or the quest it accepts finds the active quests full: nothing
    /// changed.
    /// </summary>
    NoRoom,
}

/// <summary>The outcome, the record and the economy after it (as they are when nothing changed).</summary>
public sealed record RewardResult(RewardOutcome Outcome, CharacterProgress? Progress, CharacterEconomy? Economy);

public enum QuestAcceptOutcome
{
    Accepted,

    /// <summary>The quest is one of the active quests already: nothing changed.</summary>
    AlreadyActive,

    /// <summary><see cref="CharacterProgress.MaximumActiveQuests"/> quests are active: nothing changed.</summary>
    Full,

    UnknownCharacter,
}

public sealed record QuestAcceptResult(QuestAcceptOutcome Outcome, CharacterProgress? Progress);
