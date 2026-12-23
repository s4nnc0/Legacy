using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// What the client is shown of a character's progression under <see cref="Configuration.ProgressionTestingRule.Retail"/>.
/// </summary>
public sealed record ProgressSnapshot
{
    /// <summary>The lowest Status whose title the client reads.</summary>
    public const byte TitledStatus = 17;

    /// <summary>The last title, text 24:171 "Minister" (24:161 + 10).</summary>
    public const byte MaximumTitle = 11;

    /// <summary>The generals of text 27: 27:2 "Zhao Yun" … 27:51 "Nu Wa".</summary>
    public const byte FirstGeneral = 2, LastGeneral = 51;

    /// <summary>The level from which the client gains no domestic level.</summary>
    public const byte MaximumDomesticLevel = 120;

    public const int DomesticSkills = CharacterProgress.DomesticSkills;

    private static readonly IReadOnlyList<byte> NoLevels = Array.AsReadOnly(new byte[DomesticSkills]);
    private static readonly IReadOnlyList<sbyte> NoBonuses = Array.AsReadOnly(new sbyte[DomesticSkills]);
    private static long _lastWarning = long.MinValue;

    public uint Honor { get; init; }

    public long Gold { get; init; }

    public ushort Payday { get; init; }

    public ushort Fame { get; init; }

    public byte Officer { get; init; }

    public byte Status { get; init; }

    public byte StatusTitle { get; init; }

    public byte Ore { get; init; }

    /// <summary>Commerce, Distribution, Military, Technology, Peace (five).</summary>
    public IReadOnlyList<byte> DomesticLevels { get; init; } = NoLevels;

    /// <summary>The bonuses of the five, in the same order.</summary>
    public IReadOnlyList<sbyte> DomesticBonuses { get; init; } = NoBonuses;

    /// <summary>
    /// Whether the First Battle's House report waits: the own 03:0F then carries field 16 = 1
    /// (<see cref="FirstBattleReport.ReportPending"/>).
    /// </summary>
    public bool FirstBattleReportPending { get; init; }

    /// <summary>A new character's sheet as the client is shown it: every value 0 (Recruit, rank F, no Officer).</summary>
    public static ProgressSnapshot Starting { get; } = new();

    /// <summary>The Status the client is shown: 0..20 as stored, any other value 0 (Recruit).</summary>
    public static byte ShownStatus(byte stored) => stored <= CharacterProgress.MaximumStatus ? stored : (byte)0;

    /// <summary>The title the client is shown: 1..11 with a shown Status of 17 or more, else 0.</summary>
    public static byte ShownTitle(byte status, byte title) =>
        ShownStatus(status) >= TitledStatus && title is >= 1 and <= MaximumTitle ? title : (byte)0;

    /// <summary>The Officer the client is shown: a general 2..51, else 0 (none).</summary>
    public static byte ShownOfficer(byte stored) => stored is >= FirstGeneral and <= LastGeneral ? stored : (byte)0;

    /// <summary>The domestic level the client is shown: 0..120.</summary>
    public static byte ShownDomesticLevel(byte stored) => Math.Min(stored, MaximumDomesticLevel);

    public static ProgressSnapshot Of(CharacterProgress? progress, CharacterEconomy? economy)
    {
        var levels = new byte[DomesticSkills];
        var bonuses = new sbyte[DomesticSkills];
        var domestic = progress?.Domestic ?? [];
        for (var index = 0; index < DomesticSkills && index < domestic.Count; index++)
        {
            if (domestic[index] is not { } skill)
                continue;
            levels[index] = ShownDomesticLevel(skill.Level);
            bonuses[index] = skill.Bonus;
        }
        var status = ShownStatus(progress?.Status ?? 0);
        return new ProgressSnapshot
        {
            Honor = progress?.Honor ?? 0,
            Gold = Math.Clamp(economy?.Gold ?? 0, 0, CharacterEconomy.MaximumGold),
            Payday = progress?.Payday ?? 0,
            Fame = progress?.Fame ?? 0,
            Officer = ShownOfficer(progress?.Officer ?? 0),
            Status = status,
            StatusTitle = ShownTitle(status, progress?.StatusTitle ?? 0),
            Ore = (byte)Math.Clamp(economy?.QuantityOf(ForgeRules.Ore) ?? 0, 0, byte.MaxValue),
            DomesticLevels = Array.AsReadOnly(levels),
            DomesticBonuses = Array.AsReadOnly(bonuses),
            // testing.progression retail: a quest battle's record that waits for its House report as well (SpoilsReport).
            FirstBattleReportPending = FirstBattleReport.ReportPending(progress) || SpoilsReport.QuestPending(progress),
        };
    }

    /// <summary>
    /// The shown values of a character's progress record: one read of the storage's records (their own short lock), nothing held after it.
    /// </summary>
    public static ProgressSnapshot Read(IGameRepository repository, int accountId, int characterId) =>
        Read(repository, accountId, characterId, withEconomy: false);

    /// <summary><see cref="Read(IGameRepository, int, int)"/> with the character's gold and Ore (one more read, the economy).</summary>
    public static ProgressSnapshot ReadWithEconomy(IGameRepository repository, int accountId, int characterId) =>
        Read(repository, accountId, characterId, withEconomy: true);

    private static ProgressSnapshot Read(IGameRepository repository, int accountId, int characterId, bool withEconomy)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (accountId <= 0 || characterId <= 0)
            return Starting;
        try
        {
            var progress = CharacterProgressStore.Of(repository)?.GetProgress(accountId, characterId);
            var economy = withEconomy && repository is ICharacterEconomyRepository economies
                ? economies.GetEconomy(accountId, characterId)
                : null;
            return Of(progress, economy);
        }
        catch (Exception exception) when (!PeerCompanions.IsFatal(exception))
        {
            Warn($"Progression: the progress of character {characterId} was not read ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); the client is shown the starting sheet (Recruit, Honor 0).");
            return Starting;
        }
    }

    /// <summary>One WARN line, at most one a minute.</summary>
    private static void Warn(string message)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastWarning);
        if (last != long.MinValue && now - last < 60_000)
            return;
        if (Interlocked.CompareExchange(ref _lastWarning, now, last) != last)
            return;
        ConsoleLog.Warning(message);
    }
}
