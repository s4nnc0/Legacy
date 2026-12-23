using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>
/// Where the server's consumers get their storage from (<see cref="PersistenceTestingRule"/>, <c>testing.persistence</c>).
/// </summary>
public sealed partial class PersistenceGateway : IGameRepository, IArenaHistoryRepository, IArenaRecordRepository,
    ICampaignRecordRepository, ICharacterAppearanceRepository, ICharacterEconomyRepository, IHouseIntroductionRepository,
    IOutdoorIntroductionRepository, ITestingArsenalRepository, IWeaponServiceRepository, IWeaponWearRepository,
    IBattleResultRepository, ICharacterRecordCache, IDisposable
{
    /// <summary>The values this server runs; every other combination is refused by name.</summary>
    private const PersistenceTestingRule Built = PersistenceTestingRule.None | PersistenceTestingRule.Cache |
        PersistenceTestingRule.FailFast | PersistenceTestingRule.Merged | PersistenceTestingRule.Queued | PersistenceTestingRule.Journal;

    /// <summary>The flags that make the layer: without any of them every consumer gets the storage itself.</summary>
    private const PersistenceTestingRule Layered = PersistenceTestingRule.Cache | PersistenceTestingRule.FailFast |
        PersistenceTestingRule.Queued;

    /// <summary>How often the health thread checks the writer lock and writes the metrics line.</summary>
    internal static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(30);

    /// <summary>Every flag of the rule, in bit order.</summary>
    internal static readonly IReadOnlyList<PersistenceTestingRule> Flags =
    [
        PersistenceTestingRule.Cache, PersistenceTestingRule.FailFast, PersistenceTestingRule.Merged,
        PersistenceTestingRule.Queued, PersistenceTestingRule.Journal, PersistenceTestingRule.Checkpoints,
    ];

    /// <summary>A flag and the flag it needs, checked in this order.</summary>
    private static readonly (PersistenceTestingRule Flag, PersistenceTestingRule Needs)[] Needs =
    [
        (PersistenceTestingRule.Queued, PersistenceTestingRule.Merged),
        (PersistenceTestingRule.Journal, PersistenceTestingRule.Queued),
        (PersistenceTestingRule.Checkpoints, PersistenceTestingRule.Queued),
    ];

    private static readonly PersistenceTestingRule Defined = Flags.Aggregate(PersistenceTestingRule.None, (all, flag) => all | flag);

    /// <summary>
    /// The storage interfaces of this layer: what a storage must implement to be wrapped (not the read model's and not the result queue's,
    /// which are the layer's own).
    /// </summary>
    internal static readonly IReadOnlyList<Type> StorageInterfaces = [.. typeof(PersistenceGateway).GetInterfaces()
        .Where(type => type != typeof(IDisposable) && type != typeof(ICharacterRecordCache) && type != typeof(IBattleResultGateway))
        .OrderBy(type => type.Name, StringComparer.Ordinal)];

    private static int s_watchers;

    private readonly IGameRepository _inner;
    private readonly IArenaHistoryRepository _history;
    private readonly IArenaRecordRepository _arena;
    private readonly ICampaignRecordRepository _campaign;
    private readonly ICharacterAppearanceRepository _looks;
    private readonly ICharacterEconomyRepository _economy;
    private readonly IHouseIntroductionRepository _house;
    private readonly IOutdoorIntroductionRepository _outdoor;
    private readonly ITestingArsenalRepository _arsenal;
    private readonly IWeaponServiceRepository _service;
    private readonly IWeaponWearRepository _wear;
    private readonly IBattleResultRepository _results;
    private readonly CharacterRecordCache? _records;
    private readonly SingleWriterLock? _writer;
    private readonly StorageBreaker? _breaker;
    private readonly bool _failFast;
    private readonly StorageMetrics _metrics = new();
    private readonly TimeSpan _interval;
    private readonly ManualResetEventSlim _stop = new();
    private readonly Thread? _health;
    private volatile bool _bypass;
    private long _troubleSince;
    private int _generation;
    private int _disposed;

    private PersistenceGateway(IGameRepository inner, PersistenceTestingRule rule, CharacterRecordCache? records,
        SingleWriterLock? writer, StorageBreaker? breaker, TimeSpan interval, int queueCapacity, JournalPlace? journal)
    {
        _inner = inner;
        _history = (IArenaHistoryRepository)inner;
        _arena = (IArenaRecordRepository)inner;
        _campaign = (ICampaignRecordRepository)inner;
        _looks = (ICharacterAppearanceRepository)inner;
        _economy = (ICharacterEconomyRepository)inner;
        _house = (IHouseIntroductionRepository)inner;
        _outdoor = (IOutdoorIntroductionRepository)inner;
        _arsenal = (ITestingArsenalRepository)inner;
        _service = (IWeaponServiceRepository)inner;
        _wear = (IWeaponWearRepository)inner;
        _results = (IBattleResultRepository)inner;
        _records = records;
        _writer = writer;
        _breaker = breaker;
        _failFast = (rule & PersistenceTestingRule.FailFast) != PersistenceTestingRule.None;
        _generation = writer?.Generation ?? 0;
        Rule = rule;
        _interval = interval;
        if (journal is not null)
            OpenJournal(journal);
        if ((rule & PersistenceTestingRule.Queued) != PersistenceTestingRule.None)
            StartQueue(queueCapacity);
        if (interval == Timeout.InfiniteTimeSpan)
            return;
        Interlocked.Increment(ref s_watchers);
        _health = new Thread(Watch) { IsBackground = true, Name = "storage health" };
        _health.Start();
    }

    /// <summary>The checked value this layer runs.</summary>
    public PersistenceTestingRule Rule { get; }

    /// <summary>The storage under the layer.</summary>
    internal IGameRepository Inner => _inner;

    /// <summary>The one read model the character reads come from (under cache; failFast alone has none).</summary>
    internal CharacterRecordCache ReadModel =>
        _records ?? throw new InvalidOperationException("testing.persistence without cache has no read model.");

    /// <summary>Whether the character reads come from the read model (cache).</summary>
    internal bool HasReadModel => _records is not null;

    internal StorageMetrics Metrics => _metrics;

    internal SingleWriterLock? Writer => _writer;

    /// <summary>The breaker of the PostgreSQL storage under failFast.</summary>
    internal StorageBreaker? Breaker => _breaker;

    /// <summary>Whether the character reads go to the storage because another session holds the single-writer lock.</summary>
    internal bool Bypassing => _bypass;

    public static IGameRepository Wrap(IGameRepository inner, TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(testing);
        Validate(testing.Persistence);
        if ((testing.Persistence & Layered) == PersistenceTestingRule.None || inner is PersistenceGateway)
            return inner;
        var missing = StorageInterfaces.Where(type => !type.IsInstanceOfType(inner)).Select(type => type.Name).ToArray();
        if (missing.Length > 0)
        {
            ConsoleLog.Warning($"Persistence: {inner.GetType().Name} lacks {string.Join(", ", missing)}, so it is used as it is, " +
                "without the persistence layer (testing.persistence " + Names(testing.Persistence) + ").");
            return inner;
        }
        var gateway = Open(inner, testing.Persistence, journalDirectory: testing.PersistenceJournal);
        if ((testing.Persistence & PersistenceTestingRule.Queued) != PersistenceTestingRule.None && OperatingSystem.IsWindows())
        {
            if (GracefulStop.ServePort(Environment.GetCommandLineArgs()) is { } port)
                gateway.WatchStop(GracefulStop.EventName(port), static code => Environment.Exit(code));
        }
        if (gateway.Writer is { } writer)
            ConsoleLog.Info($"Storage: this server is the single writer of PostgreSQL {writer.Place} (testing.persistence " +
                $"{Names(testing.Persistence)}); another server under cache on them stops at its start.");
        if (gateway.Breaker is not null)
            ConsoleLog.Info($"Storage: PostgreSQL calls of the players' threads run with {StorageTimeouts.Players.Text}, the " +
                $"start's work with {StorageTimeouts.Elsewhere.Text}, the " +
                ((testing.Persistence & PersistenceTestingRule.Merged) == PersistenceTestingRule.None
                    ? "writes of a battle's end"
                    : $"Arena/Confront result of a battle's end with {PostgresGameRepository.ResultLimits.Text} on at most " +
                      $"{PostgresGameRepository.ResultPoolSize} sessions of its own and no breaker" +
                      ((testing.Persistence & PersistenceTestingRule.Queued) == PersistenceTestingRule.None
                          ? ""
                          : $" (one a player's thread applies first: {PostgresGameRepository.PlayerResultLimits.Text} on at most " +
                            $"{PostgresGameRepository.PlayerResultPoolSize} sessions of its own)") +
                      ((testing.Persistence & PersistenceTestingRule.Journal) == PersistenceTestingRule.None
                          ? ", its Campaign record and First Battle"
                          : ", and its First Battle")) +
                $" unchanged with {((PostgresGameRepository)inner).LimitsAsBefore().Text} and no breaker" +
                ((testing.Persistence & PersistenceTestingRule.Journal) == PersistenceTestingRule.None
                    ? ""
                    : $"; the Campaign record of a battle's end keyed on the players' result sessions " +
                      $"({PostgresGameRepository.PlayerResultLimits.Text}) through the breaker, or into the journal") +
                $"; after a connection error every call of the players fails at once for 2 s (testing.persistence " +
                $"{Names(testing.Persistence)}).");
        return gateway;
    }

    internal static PersistenceGateway Open(IGameRepository inner, PersistenceTestingRule rule,
        Func<Func<int, int, Character?>, CharacterRecordCache>? readModel = null, TimeSpan? health = null,
        Func<Npgsql.NpgsqlConnection>? lockSession = null, StorageBreaker? breaker = null,
        int queueCapacity = ResultWriter.DefaultCapacity, string? journalDirectory = null, int journalLimit = ResultJournal.DefaultLimit,
        TimeSpan? journalPruneEvery = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        Validate(rule);
        if ((rule & Layered) == PersistenceTestingRule.None)
            throw new ArgumentException($"testing.persistence {Names(rule)} makes no layer.", nameof(rule));
        // The journal's side of a storage is the layer's own, at its start; no consumer asks for it.
        var hidden = inner.GetType().GetInterfaces()
            .Where(type => type.Assembly == typeof(IGameRepository).Assembly && !type.IsAssignableFrom(typeof(PersistenceGateway)) &&
                           type != typeof(IResultJournalStorage))
            .Select(type => type.Name).Order(StringComparer.Ordinal).ToArray();
        if (hidden.Length > 0)
            throw new InvalidOperationException($"testing.persistence {Names(rule)}: the storage {inner.GetType().Name} has " +
                $"{string.Join(", ", hidden)}, which the persistence layer does not pass on; the layer would hide that capability.");
        var postgres = inner as PostgresGameRepository;
        var fast = (rule & PersistenceTestingRule.FailFast) != PersistenceTestingRule.None && postgres is not null
            ? postgres.UseTimeouts(StorageTimeouts.Players, StorageTimeouts.Elsewhere, breaker ?? new StorageBreaker(postgres.Place))
            : null;
        var cached = (rule & PersistenceTestingRule.Cache) != PersistenceTestingRule.None;
        var records = !cached
            ? null
            : postgres?.Records ?? (readModel ?? (static load => new CharacterRecordCache(load)))(inner.GetCharacter);
        var writer = !cached || postgres is null ? null : SingleWriterLock.Take(lockSession ?? postgres.OpenSession);
        // Under journal its directory (the default place when none is named); without it a named directory only, where a journal an earlier
        // start left is applied.
        var pruneEvery = journalPruneEvery ?? ResultWriter.PruneEvery;
        var journal = (rule & PersistenceTestingRule.Journal) != PersistenceTestingRule.None
            ? new JournalPlace(ResultJournal.DirectoryFor(journalDirectory ?? ""), true, journalLimit, pruneEvery)
            : string.IsNullOrWhiteSpace(journalDirectory)
                ? null
                : new JournalPlace(ResultJournal.DirectoryFor(journalDirectory), false, journalLimit, pruneEvery);
        try
        {
            return new PersistenceGateway(inner, rule, records, writer, fast, health ?? HealthInterval, queueCapacity, journal);
        }
        catch
        {
            writer?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> for a bit outside the rule, for a flag without the flag it needs, and for a value this
    /// server does not run; the first of these, in that order, is the one named.
    /// </summary>
    internal static void Validate(PersistenceTestingRule rule)
    {
        if ((rule & ~Defined) != PersistenceTestingRule.None)
            throw new InvalidDataException(
                $"testing.persistence must be none or a combination of {string.Join(", ", Flags.Take(Flags.Count - 1).Select(Name))} " +
                $"and {Name(Flags[^1])}; the configuration gives {rule:D}.");
        foreach (var (flag, needs) in Needs)
            if ((rule & flag) != PersistenceTestingRule.None && (rule & needs) == PersistenceTestingRule.None)
                throw new InvalidDataException(
                    $"testing.persistence: {Name(flag)} needs {Name(needs)}; the configuration gives {Names(rule)}.");
        var missing = rule & ~Built;
        if (missing != PersistenceTestingRule.None)
            throw new InvalidDataException(
                $"testing.persistence: {Names(missing)} is not built in this server, which runs {Names(Built)}; " +
                $"the configuration gives {Names(rule)}.");
    }

    /// <summary>The start line of a checked value: its configuration names and what the players' changes go through.</summary>
    internal static string Describe(PersistenceTestingRule rule)
    {
        Validate(rule);
        const string Battles = "a finished Arena/Confront battle saves its receipt and records, and under weaponDurability " +
            "wear then its weapon wear, on the thread that ends it, before its last packets and 64:02; an IO/PostgreSQL " +
            "error there is logged and 64:02 still goes out";
        const string Cached = "a layer over the storage: a character's record (identity, look, weapons, House) " +
            "comes from the read model of the storage, at most 30 s old, and every character write through the layer " +
            "drops it after the storage returns; gold, Legacy Points, items, records and weapon copies are read and decided " +
            "in the storage's own transaction; on PostgreSQL one server keeps one database and schema, while another " +
            "session holds its single-writer lock the character reads go to the database, and a lock taken again on a new " +
            "session drops every kept record first; one 'Storage: cache' line every 30 s when a number changed";
        const string Direct = "a layer over the storage, without a read model: every read goes to the storage; one 'Storage:' " +
            "line every 30 s when a number changed";
        const string Fast = "on PostgreSQL a call of the players' threads gives up after 3 s to connect or to wait for a " +
            "pooled connection, 3 s per command and 0.5 s for the cancel, the start's work after 10 s; after a connection " +
            "error (none opened, one broken by silence, or a PostgreSQL class 08, 53 or 57P error; one session the server " +
            "ended fails only its own call unless a second one ends within 2 s) every call of the players fails at once for 2 s, a " +
            "read-model hit still answers, then one call tries again; while calls run and none has ended for 4 s every new " +
            "call fails at once; a lock wait, a deadlock, a statement or lock timeout and an exhausted pool never do that; a " +
            "Market, Antiques or Blacksmith trade answers its failure for any error of the storage; ";
        const string FastBattles = "the writes of a battle's end keep the storage's own limits and never meet the breaker";
        const string FastMerged = "the Campaign record and First Battle of a battle's end keep the storage's own limits and " +
            "never meet the breaker";
        const string FastJson = "; JSON keeps its calls unchanged";
        const string Merged = "a finished Arena/Confront battle saves its receipt, records and weapon wear in one transaction " +
            "(one save on JSON) keyed by the match id, all of it or none of it, on the thread that ends it, before its last " +
            "packets and 64:02 (when another thread of the match took the write, 64:02 waits for it); a result already saved " +
            "changes nothing; on PostgreSQL that transaction runs on sessions of its own (at most 16; connect 3 s, command 5 s, " +
            "cancel wait 0.5 s; a row lock waited for at most 2 s, a statement at most 5 s, the transaction at most 5 s from " +
            "its call, checked between its steps) and never meets a breaker; a transient error is tried again (at most 3 " +
            "attempts, a new one only within 12 s of the first, after 0.2 s and 0.5 s); a result not saved in the end is " +
            "written whole to stderr as one 'persistence-rejected' JSON line, its error is logged, nothing of that battle is " +
            "kept, and 64:02 still goes out";
        const string Queued = "a finished Arena/Confront battle's last packets leave at once, and its receipt, records and " +
            "weapon wear go as one result keyed by the match id (one transaction, one save on JSON, all of it or none of it) " +
            "to the thread 'battle results' (a queue of 256, in order); 64:02, the Results lease and the settlement pair " +
            "500 ms after 64:02 wait until that result is committed; a transient error is tried again while it is first in " +
            "the queue (after 0.25, 0.5 and 1 s, then every 2 s, a warning at the first error and every 10 s), and 64:02 " +
            "waits meanwhile; a result the storage refuses for good is written whole to stderr as one " +
            "'persistence-rejected' JSON line with an error line, and its 64:02 goes out; a full queue, or one closed at " +
            "the exit, leaves the result to the battle's thread as under merged; a town write, an economy read or a War " +
            "Records read of a character first applies that character's results still queued, on its own thread (on " +
            "PostgreSQL on at most 4 sessions of its own, connect 1 s, command 1 s, a statement or lock wait 0.5 s, through " +
            "the breaker like every call of a player, and with the call after it within 3 s in all), never another player's " +
            "body; a launch waits at most 2 s for its players' results, then reads the last committed loadout; at the exit " +
            "the queue has 8 s, a result a player's thread applied is released, and every other one left is written whole " +
            "to stderr with an error line; on Windows the event Local\\Legacy-Stop-<game port> runs " +
            "the same drain and ends the server";
        const string Journal = "; under journal a result the storage cannot take now (a transient error, the breaker open, a " +
            "full or closed queue) goes to the result journal instead, <storage identity>.jsonl in testing.persistenceJournal " +
            "(default %LOCALAPPDATA%\\Legacy\\results, $STATE_DIRECTORY under systemd), a group with one fsync, and its 64:02 " +
            "leaves after that fsync; while the journal holds a result every new one goes behind it, and the journal is applied " +
            "oldest first (after a transient error again after 1, 2, 4, 8 and then every 10 s) until it is empty; every battle " +
            "result is keyed (applied_results on PostgreSQL, AppliedResults in the JSON save, 30 days) and applied once, also " +
            "after a crash: a start applies the journal before any listener; a Campaign battle's record is keyed by its process, " +
            "battle and character and is committed or journaled before its 64:02; a result refused for good goes whole to " +
            "persistence-rejected.jsonl beside the journal with one fsync; at the exit what the writer did not release goes to " +
            "the journal; a result neither the queue nor the journal takes waits behind the queue with its 64:02 held, never " +
            "written on the battle's thread; the journal is applied on a thread of its own, never the writer's";
        var cached = (rule & PersistenceTestingRule.Cache) != PersistenceTestingRule.None;
        var merged = (rule & PersistenceTestingRule.Merged) != PersistenceTestingRule.None;
        var queued = (rule & PersistenceTestingRule.Queued) != PersistenceTestingRule.None;
        var battles = queued
            ? Queued + ((rule & PersistenceTestingRule.Journal) != PersistenceTestingRule.None ? Journal : "")
            : merged ? Merged : Battles;
        if ((rule & PersistenceTestingRule.FailFast) == PersistenceTestingRule.None)
            return cached
                ? $"Persistence: {Names(rule)} ({Cached}; {battles})."
                : queued
                    ? $"Persistence: {Names(rule)} (a layer over the storage for the battle results' queue, without a read " +
                      $"model or time limits: every other call is the storage's own; {battles})."
                    : merged
                        ? $"Persistence: {Names(rule)} (the storage itself: no layer, thread or journal; {battles})."
                        : $"Persistence: {Names(rule)} (the storage itself: no layer, thread or journal; {battles}).";
        const string FastJournal = "First Battle of a battle's end keeps the storage's own limits and never meets the breaker, " +
            "and its Campaign record runs keyed on the players' result sessions, through the breaker, or goes to the journal";
        var fastEnd = (rule & PersistenceTestingRule.Journal) != PersistenceTestingRule.None ? FastJournal : merged ? FastMerged : FastBattles;
        return $"Persistence: {Names(rule)} ({(cached ? Cached : Direct)}; {Fast}{fastEnd}{FastJson}; {battles}).";
    }

    internal static string Names(PersistenceTestingRule rule) => rule == PersistenceTestingRule.None
        ? "none"
        : string.Join(", ", Flags.Where(flag => (rule & flag) != PersistenceTestingRule.None).Select(Name));

    private static string Name(PersistenceTestingRule flag) => JsonNamingPolicy.CamelCase.ConvertName(flag.ToString());

    /// <summary>
    /// The health check, on the health thread every <see cref="HealthInterval"/>: the writer lock, then the metrics line.
    /// </summary>
    internal void CheckOnce()
    {
        if (_writer is { } writer)
        {
            var state = writer.Check();
            var now = Environment.TickCount64;
            var since = _troubleSince == 0 ? 0 : (now - _troubleSince) / 1000;
            if (state == SingleWriterState.Held)
            {
                var regained = writer.Generation != _generation;
                if (regained)
                {
                    _records?.BumpAll();
                    _generation = writer.Generation;
                }
                var answeredAgain = _troubleSince != 0;
                _bypass = false;
                _troubleSince = 0;
                if (regained)
                    ConsoleLog.Warning($"Storage: the single-writer lock of PostgreSQL {writer.Place} is held again on a new " +
                        $"session{(answeredAgain ? $" after {since} s" : "")}; every kept character record is read again.");
                else if (answeredAgain)
                    ConsoleLog.Info($"Storage: PostgreSQL {writer.Place} answers the single-writer check again after {since} s; " +
                        "the lock stayed with its session.");
            }
            else
            {
                if (_troubleSince == 0)
                    _troubleSince = now;
                if (state == SingleWriterState.HeldByOther)
                {
                    _bypass = true;
                    ConsoleLog.Error($"Storage: the single-writer lock of PostgreSQL {writer.Place} is lost and could not be taken " +
                        $"again, another session holds it ({since} s); character records are read from the database until it " +
                        $"is (cache bypass {_metrics.BypassReads}).");
                }
                else
                    ConsoleLog.Warning($"Storage: PostgreSQL {writer.Place} did not answer the single-writer check ({writer.LastError}; " +
                        $"{since} s); {(writer.Held ? "the lock's session is kept" : "the lock's session is gone and is taken again at the next check")}, " +
                        $"and character records are read {(_bypass ? "from the database (cache bypass)" : "from the read model, at most 30 s old")}.");
            }
        }
        _metrics.Report(_records, _writer, _bypass, _breaker, QueueLine());
    }

    private void Watch()
    {
        try
        {
            while (!_stop.Wait(_interval))
            {
                try
                {
                    CheckOnce();
                }
                catch (Exception exception)
                {
                    ConsoleLog.Warning($"Storage: the health check failed ({exception.GetType().Name}: {exception.Message}).");
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref s_watchers);
        }
    }

    /// <summary>
    /// Drains the result queue (as at the exit) and removes its exit drain, stops the health thread, unlocks the writer lock and disposes
    /// the storage this layer stands for.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _stopEvent?.Dispose();
        StopQueue();
        CloseJournal();
        _stop.Set();
        if (_health is { } thread && thread != Thread.CurrentThread)
            thread.Join();
        _writer?.Dispose();
        (_inner as IDisposable)?.Dispose();
    }
}
