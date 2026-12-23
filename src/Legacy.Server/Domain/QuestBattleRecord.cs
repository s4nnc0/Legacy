using System.Text.Json.Serialization;

namespace Legacy.Server.Domain;

/// <summary>How a quest battle ended; both are "Quest complete" (Results byte 2 = 5).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuestBattleOutcome>))]
public enum QuestBattleOutcome
{
    /// <summary>The goal within the time limit.</summary>
    Goal,

    /// <summary>The time limit.</summary>
    TimeUp,
}

/// <summary>
/// The end of one quest battle as its one save wrote it (<see cref="Persistence.IQuestProgressRepository.TryRecordBattle"/>).
/// </summary>
public sealed record QuestBattleRecord(string Key, ushort QuestId, QuestBattleOutcome Outcome, byte Evaluation, byte Mode, ushort Knockouts,
    byte Withdrawals, byte Occupied, byte Upgrades, uint Honor, DateTimeOffset At)
{
    /// <summary>The records a progress record keeps, the latest last.</summary>
    public const int Kept = 8;

    /// <summary>The key of a quest's battle record (one a character and quest; the scheme of the reward keys, "&lt;q&gt;/…").</summary>
    public static string KeyOf(ushort questId) => $"{questId}/battle";

    /// <summary>The attempt of the active quest the record ended.</summary>
    public int Attempt { get; init; }

    /// <summary>The character's Honor before the battle's.</summary>
    public uint HonorBase { get; init; }

    /// <summary>The support item taken into the battle (0: none).</summary>
    public ushort SupportItem { get; init; }

    /// <summary>The special item taken into the battle (0: none).</summary>
    public ushort SpecialItem { get; init; }

    public uint? SupportHonor { get; init; }

    /// <summary>The Honor the battle gave.</summary>
    [JsonIgnore]
    public uint AwardedHonor => SupportHonor ?? Honor;

    /// <summary>
    /// The item pieces the battle left for the House report's "Items Acquired": one entry a piece, the pieces of one id one after another,
    /// gems 1..5 and Ore 174 among them.
    /// </summary>
    public IReadOnlyList<ushort> Spoils { get; init; } = [];

    /// <summary>The weapons the battle left: one catalog id an entry.</summary>
    public IReadOnlyList<ushort> Weapons { get; init; } = [];

    public IReadOnlyList<WeaponInstance> WeaponCopies { get; init; } = [];

    /// <summary>
    /// The gear pieces the battle left: one catalog id a piece (<see cref="Game.Scenario.RetailWardrobe.DrawnGear"/> keeps the ones the
    /// client can draw for the character).
    /// </summary>
    public IReadOnlyList<ushort> Gear { get; init; } = [];

    /// <summary>The Old Coins the battle left: one coin id an entry.</summary>
    public IReadOnlyList<ushort> Coins { get; init; } = [];

    /// <summary>
    /// The report's outcome: 0 / 1 a victory (a quest battle's goal and its time limit both), 2 a draw, 3 / 4 a defeat, 6 a failed quest.
    /// </summary>
    public byte ResultOutcome { get; init; }

    /// <summary>The report's class: 0 Veteran, 2 Novice (and Training), 3 Musou; null: a quest battle's (2).</summary>
    public byte? ResultClass { get; init; }

    /// <summary>
    /// Whether the House report's C2S 035F settled it (its spoils given once; the own 03:0F's field 16 no longer for it).
    /// </summary>
    public bool Reported { get; init; }
}
