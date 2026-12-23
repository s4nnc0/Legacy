using System.Diagnostics;
using Legacy.Server.Persistence.Gateway;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>
/// The storage's sessions under <c>testing.persistence: failFast</c>, and the battle-result transaction of <c>merged</c> on a data source
/// of its own.
/// </summary>
public sealed partial class PostgresGameRepository : IBattleResultRepository
{
    /// <summary>The limits of the battle-result sessions: connect 3 s, command 5 s, cancel wait 0.5 s.</summary>
    internal static readonly StorageTimeouts ResultLimits = new(3, 5, 500);

    /// <summary>The most sessions the battle results hold at once (each battle that ends writes on its own thread).</summary>
    internal const int ResultPoolSize = 16;

    /// <summary>The time of one battle-result transaction, from its call (the wait for a session included).</summary>
    internal static readonly TimeSpan ResultTransactionLimit = TimeSpan.FromSeconds(5);

    /// <summary>The row-lock wait and the statement limit of one battle-result transaction.</summary>
    internal const string ResultLockWait = "2s", ResultStatementLimit = "5s";

    /// <summary>The connection string the storage was opened with.</summary>
    private readonly string _connectionString;

    private readonly Lock _sources = new();
    private NpgsqlDataSource? _patient;
    private NpgsqlDataSource? _asBefore;
    private NpgsqlDataSource? _results;
    private StorageBreaker? _breaker;

    [ThreadStatic] private static bool t_patient;
    [ThreadStatic] private static bool t_asBefore;
    [ThreadStatic] private static bool t_results;

    public BattleResultOutcome ApplyBattleResult(BattleResult result, Func<int, int> roll)
    {
        // With the keys of the result journal on, the key is kept first and a Campaign result is taken (Journal.cs).
        var keyed = _keyed;
        var (receipt, campaign) = keyed ? BattleResults.KeyedOf(result, roll) : (BattleResults.ArenaReceiptOf(result, roll), null);
        int[] characters = receipt is null
            ? [campaign!.CharacterId]
            : receipt.Participants.Select(item => item.CharacterId).Concat(result.Wear.Select(entry => entry.CharacterId)).ToArray();
        var forPlayer = t_resultForPlayer;
        var limit = ResultTransactionLimit;
        var (lockWait, statementLimit) = (ResultLockWait, ResultStatementLimit);
        if (forPlayer)
        {
            // A help-along: what is left of the player's request, at most its own limit; each statement and lock wait shorter.
            var left = RequestLeft();
            if (left < MinimumRequestLeft)
                throw RequestSpent();
            limit = left < PlayerResultTransactionLimit ? left.Value : PlayerResultTransactionLimit;
            lockWait = statementLimit = Math.Min(PlayerResultStatementMilliseconds, (int)Math.Ceiling(limit.TotalMilliseconds))
                .ToString(System.Globalization.CultureInfo.InvariantCulture) + "ms";
        }
        var due = new ResultDeadline(limit);
        var outer = t_results;
        t_results = true;
        try
        {
            var outcome = Run((connection, transaction) =>
            {
                due.Check();
                using (var limits = new NpgsqlCommand($"set local lock_timeout = '{lockWait}'; " +
                           $"set local statement_timeout = '{statementLimit}'", connection, transaction))
                    limits.ExecuteNonQuery();
                due.Check();
                LockCharactersInOrder(connection, transaction, characters);
                due.Check();
                if (keyed)
                {
                    if (!KeepResultKey(connection, transaction, result))
                        return new BattleResultOutcome(false, []);
                    if (receipt is null)
                        return new BattleResultOutcome(RecordCampaignIn(connection, transaction, campaign!, out var spirit), []) { Spirit = spirit };
                    due.Check();
                }
                if (!RecordArenaMatchIn(connection, transaction, receipt!, due))
                    return new BattleResultOutcome(false, []);
                due.Check();
                return new BattleResultOutcome(true, WearWeaponsIn(connection, transaction, result.Wear, roll, due).AsReadOnly());
            });
            // testing.spirits campaign: the line of a Spirit given with a Campaign record, after the transaction.
            CampaignSpiritStore.Log("PostgreSQL", campaign?.CharacterId ?? 0, campaign?.BattleKey ?? 0, outcome.Spirit);
            return outcome;
        }
        finally
        {
            t_results = outer;
        }
    }

    /// <summary>
    /// The end of one battle-result transaction's time: <see cref="Check"/> before a step throws once the time is past, and the transaction
    /// rolls back.
    /// </summary>
    private sealed class ResultDeadline(TimeSpan limit)
    {
        private readonly long _started = Stopwatch.GetTimestamp();

        public void Check()
        {
            if (Stopwatch.GetElapsedTime(_started) < limit)
                return;
            var text = $"the battle result's transaction ran past its {limit.TotalSeconds:0} s and is rolled back";
            throw new IOException($"PostgreSQL: {text}.", new TimeoutException(text + "."));
        }
    }

    /// <summary>The battle-result data source, made once at the first result (no session is opened by making it).</summary>
    private NpgsqlDataSource ResultSource
    {
        get
        {
            var source = Volatile.Read(ref _results);
            if (source is not null)
                return source;
            lock (_sources)
            {
                if (_results is null)
                {
                    var settings = new NpgsqlConnectionStringBuilder(_connectionString)
                    {
                        Timeout = ResultLimits.ConnectSeconds,
                        CommandTimeout = ResultLimits.CommandSeconds,
                        CancellationTimeout = ResultLimits.CancelMilliseconds,
                        MaxPoolSize = ResultPoolSize,
                    };
                    settings.MinPoolSize = Math.Min(settings.MinPoolSize, ResultPoolSize);
                    Volatile.Write(ref _results, NpgsqlDataSource.Create(settings.ConnectionString));
                }
                return _results!;
            }
        }
    }

    /// <summary>
    /// The limits and the pool size the battle-result sessions run with, read back from the data source's own connection string (which
    /// holds no password); null before the first result.
    /// </summary>
    internal (StorageTimeouts Limits, int PoolSize)? ResultSessions()
    {
        if (Volatile.Read(ref _results) is not { } source)
            return null;
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        return (new StorageTimeouts(settings.Timeout, settings.CommandTimeout, settings.CancellationTimeout), settings.MaxPoolSize);
    }

    /// <summary>The breaker of the players' calls, once <see cref="UseTimeouts"/> ran.</summary>
    internal StorageBreaker? Breaker => Volatile.Read(ref _breaker);

    /// <summary>"PostgreSQL host:port/database" for the lines (no user, no password).</summary>
    internal string Place
    {
        get
        {
            var settings = new NpgsqlConnectionStringBuilder(_connectionString);
            return $"PostgreSQL {settings.Host}:{settings.Port}/{settings.Database}";
        }
    }

    internal StorageBreaker UseTimeouts(StorageTimeouts players, StorageTimeouts elsewhere, StorageBreaker breaker)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(elsewhere);
        ArgumentNullException.ThrowIfNull(breaker);
        lock (_sources)
        {
            if (_breaker is { } current)
                return current;
            var fast = Create(players);
            try
            {
                _patient = Create(elsewhere);
            }
            catch
            {
                fast.Dispose();
                throw;
            }
            _asBefore = _data;
            _data = fast;
            Volatile.Write(ref _breaker, breaker);
        }
        return breaker;
    }

    /// <summary>Runs <paramref name="work"/> on this thread with the limits of work outside the players' threads.</summary>
    internal T Patiently<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var outer = t_patient;
        t_patient = true;
        try
        {
            return work();
        }
        finally
        {
            t_patient = outer;
        }
    }

    internal T AsBefore<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var outer = t_asBefore;
        t_asBefore = true;
        try
        {
            return work();
        }
        finally
        {
            t_asBefore = outer;
        }
    }

    /// <summary>The limits of the calls (the constructor's data source), once <see cref="UseTimeouts"/> ran.</summary>
    internal StorageTimeouts LimitsAsBefore()
    {
        var source = _asBefore ?? throw new InvalidOperationException("No data source until UseTimeouts.");
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        return new StorageTimeouts(settings.Timeout, settings.CommandTimeout, settings.CancellationTimeout);
    }

    /// <summary>
    /// The limits a data source of this storage runs with, read back from its own connection string (which holds no password).
    /// </summary>
    internal StorageTimeouts LimitsOf(bool patient)
    {
        var source = patient ? _patient ?? throw new InvalidOperationException("No patient data source before UseTimeouts.") : _data;
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        return new StorageTimeouts(settings.Timeout, settings.CommandTimeout, settings.CancellationTimeout);
    }

    /// <summary>
    /// The GSS encryption mode of every data source of this storage once <see cref="UseTimeouts"/> ran, read back from their own connection
    /// strings.
    /// </summary>
    internal IReadOnlyList<GssEncryptionMode> GssModes() =>
        new[] { _data, _patient ?? throw new InvalidOperationException("No patient data source before UseTimeouts."), _asBefore!,
                ResultSource, PlayerResultSource }
            .Select(source => new NpgsqlConnectionStringBuilder(source.ConnectionString).GssEncryptionMode)
            .ToArray();

    /// <summary>The data source of this thread's call.</summary>
    private NpgsqlDataSource Source => t_results ? (t_resultForPlayer ? PlayerResultSource : ResultSource)
        : t_patient && _patient is { } patient ? patient
        : t_asBefore && _asBefore is { } asBefore ? asBefore
        : _data;

    /// <summary>The breaker this thread's call passes.</summary>
    private StorageBreaker? CallBreaker =>
        t_results && !t_resultForPlayer || t_patient || t_asBefore ? null : Volatile.Read(ref _breaker);

    /// <summary>Before a read-model request waits for another request's read of the same character.</summary>
    private void RefuseJoin() => CallBreaker?.ThrowIfRefusing();

    private NpgsqlDataSource Create(StorageTimeouts limits) => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_connectionString)
    {
        Timeout = limits.ConnectSeconds,
        CommandTimeout = limits.CommandSeconds,
        CancellationTimeout = limits.CancelMilliseconds,
    }.ConnectionString);
}
