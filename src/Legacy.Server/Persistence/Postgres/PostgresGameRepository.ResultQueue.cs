using System.Diagnostics;
using System.Globalization;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The battle-result transaction when a player's thread runs it.</summary>
public sealed partial class PostgresGameRepository
{
    /// <summary>The limits of the result sessions of a player's thread: connect 1 s, command 1 s, cancel wait 0.5 s.</summary>
    internal static readonly Gateway.StorageTimeouts PlayerResultLimits = new(1, 1, 500);

    /// <summary>The most sessions the players' threads hold at once for queued results.</summary>
    internal const int PlayerResultPoolSize = 4;

    /// <summary>The longest time of one battle-result transaction a player's thread runs, from its call.</summary>
    internal static readonly TimeSpan PlayerResultTransactionLimit = TimeSpan.FromSeconds(3);

    /// <summary>The statement limit and the row-lock wait of that transaction, in milliseconds.</summary>
    internal const int PlayerResultStatementMilliseconds = 500;

    /// <summary>The time a player's request that applies battle results first has in all, from its first help-along.</summary>
    internal static readonly TimeSpan PlayerRequestLimit = TimeSpan.FromSeconds(3);

    /// <summary>The least time left for a call of that request to start.</summary>
    internal static readonly TimeSpan MinimumRequestLeft = TimeSpan.FromMilliseconds(100);

    [ThreadStatic] private static bool t_resultForPlayer;

    /// <summary>The end of this thread's player request (a <see cref="Stopwatch"/> time), 0 without one.</summary>
    [ThreadStatic] private static long t_requestEnds;

    private NpgsqlDataSource? _playerResults;

    /// <summary>The time of a player's request on its thread, from <see cref="StartRequest"/> until it is disposed.</summary>
    internal readonly struct RequestTime : IDisposable
    {
        private readonly long _outer;

        internal RequestTime(long outer)
        {
            _outer = outer;
            Started = true;
        }

        /// <summary>Whether this request's time runs (false for the default value: no help-along, no limit).</summary>
        public bool Started { get; }

        public void Dispose()
        {
            if (Started)
                t_requestEnds = _outer;
        }
    }

    /// <summary>
    /// Starts the time of the player's request on this thread (<see cref="PlayerRequestLimit"/>, or less inside a request already running);
    /// the returned value ends it when disposed.
    /// </summary>
    internal RequestTime StartRequest()
    {
        var outer = t_requestEnds;
        var ends = Stopwatch.GetTimestamp() + (long)(PlayerRequestLimit.TotalSeconds * Stopwatch.Frequency);
        t_requestEnds = outer != 0 ? Math.Min(outer, ends) : ends;
        return new RequestTime(outer);
    }

    /// <summary>What is left of this thread's player request (null: none runs).</summary>
    private static TimeSpan? RequestLeft()
    {
        var ends = t_requestEnds;
        return ends == 0 ? null : TimeSpan.FromSeconds((double)(ends - Stopwatch.GetTimestamp()) / Stopwatch.Frequency);
    }

    /// <summary>The error of a call that starts after its player request's time is spent (transient; nothing was sent).</summary>
    private static IOException RequestSpent()
    {
        var text = $"the player's request spent its {PlayerRequestLimit.TotalSeconds:0} s applying its battle results first";
        return new IOException($"PostgreSQL: {text}.", new TimeoutException(text + "."));
    }

    /// <summary>Before a call of a player's request (not a battle result).</summary>
    private static int? RequestMilliseconds()
    {
        if (RequestLeft() is not { } left)
            return null;
        if (left < MinimumRequestLeft)
            throw RequestSpent();
        return (int)Math.Ceiling(left.TotalMilliseconds);
    }

    /// <summary>The first statement of a call inside a player's request: every statement and lock wait at most what is left.</summary>
    private static void LimitToRequest(NpgsqlConnection connection, NpgsqlTransaction transaction, int milliseconds)
    {
        var limit = milliseconds.ToString(CultureInfo.InvariantCulture) + "ms";
        using var command = new NpgsqlCommand($"set local lock_timeout = '{limit}'; set local statement_timeout = '{limit}'",
            connection, transaction);
        command.ExecuteNonQuery();
    }

    /// <summary>Runs <paramref name="work"/> on this thread with the battle results' limits of a player's thread.</summary>
    internal T ForPlayer<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var outer = t_resultForPlayer;
        t_resultForPlayer = true;
        try
        {
            return work();
        }
        finally
        {
            t_resultForPlayer = outer;
        }
    }

    /// <summary>The result data source of the players' threads, made once at its first use (no session is opened by making it).</summary>
    private NpgsqlDataSource PlayerResultSource
    {
        get
        {
            var source = Volatile.Read(ref _playerResults);
            if (source is not null)
                return source;
            lock (_sources)
            {
                if (_playerResults is null)
                {
                    var settings = new NpgsqlConnectionStringBuilder(_connectionString)
                    {
                        Timeout = PlayerResultLimits.ConnectSeconds,
                        CommandTimeout = PlayerResultLimits.CommandSeconds,
                        CancellationTimeout = PlayerResultLimits.CancelMilliseconds,
                        MaxPoolSize = PlayerResultPoolSize,
                    };
                    settings.MinPoolSize = Math.Min(settings.MinPoolSize, PlayerResultPoolSize);
                    Volatile.Write(ref _playerResults, NpgsqlDataSource.Create(settings.ConnectionString));
                }
                return _playerResults!;
            }
        }
    }

    /// <summary>
    /// The limits and the pool size of the result sessions of the players' threads, read back from the data source's own connection string
    /// (which holds no password).
    /// </summary>
    internal (Gateway.StorageTimeouts Limits, int PoolSize)? PlayerResultSessions()
    {
        if (Volatile.Read(ref _playerResults) is not { } source)
            return null;
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString);
        return (new Gateway.StorageTimeouts(settings.Timeout, settings.CommandTimeout, settings.CancellationTimeout), settings.MaxPoolSize);
    }
}
