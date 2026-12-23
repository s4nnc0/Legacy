using System.Data;
using Npgsql;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>What one check of the single-writer lock found.</summary>
internal enum SingleWriterState
{
    /// <summary>This process holds the lock: its session answered the ping, or a new session took the lock.</summary>
    Held,

    /// <summary>The session is gone and another session holds the lock: another server writes the database and schema.</summary>
    HeldByOther,

    /// <summary>The database did not answer in time.</summary>
    Unanswered,
}

/// <summary>One server per PostgreSQL database and schema under <c>testing.persistence: cache</c>.</summary>
internal sealed class SingleWriterLock : IDisposable
{
    /// <summary>"LEGACY": the first key of the pair; the second is the hash of the schema.</summary>
    internal const int ServerKey = 0x4C474359;

    /// <summary>The limit of the try and the unlock, so a check never waits the data source's default command timeout.</summary>
    private const int CommandSeconds = 3;

    private const string TrySql =
        "select pg_try_advisory_lock(@k, hashtext(coalesce(current_schema(), ''))), current_database(), " +
        "coalesce(current_schema(), ''), pg_backend_pid()";

    private const string UnlockSql = "select pg_advisory_unlock(@k, hashtext(coalesce(current_schema(), '')))";

    private readonly Func<NpgsqlConnection> _open;
    private NpgsqlConnection? _session;

    private SingleWriterLock(Func<NpgsqlConnection> open, NpgsqlConnection session, string database, string schema, int pid)
    {
        _open = open;
        _session = session;
        Database = database;
        Schema = schema;
        SessionPid = pid;
        Generation = 1;
    }

    public string Database { get; }

    public string Schema { get; }

    /// <summary>The backend of the session holding the lock, 0 while none does.</summary>
    public int SessionPid { get; private set; }

    /// <summary>Whether a session that took the lock is still open (the lock is then this process's).</summary>
    public bool Held => SessionPid != 0;

    /// <summary>Sessions that have taken the lock in this process: 1 after the take, one more at every new session.</summary>
    public int Generation { get; private set; }

    /// <summary>What the last check found (<see cref="SingleWriterState.Held"/> after the take).</summary>
    public SingleWriterState State { get; private set; }

    /// <summary>The error of the last check that found no answer, as "Type: message".</summary>
    public string LastError { get; private set; } = "";

    /// <summary>The ping and its limit in seconds.</summary>
    internal string PingSql { get; set; } = "select 1";

    internal int PingSeconds { get; set; } = 3;

    public string Place => $"database '{Database}', schema '{Schema}'";

    /// <summary>Opens a session and takes the lock on it.</summary>
    public static SingleWriterLock Take(Func<NpgsqlConnection> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        NpgsqlConnection? session = null;
        try
        {
            session = open();
            var (taken, database, schema, pid) = TryLock(session);
            if (!taken)
                throw new InvalidOperationException(
                    $"testing.persistence cache: another server already holds PostgreSQL database '{database}', schema '{schema}' " +
                    "(its single-writer lock); under cache one server keeps one database and schema. Stop the other server, " +
                    "or start this one under none.");
            var held = new SingleWriterLock(open, session, database, schema, pid);
            session = null;
            return held;
        }
        catch (NpgsqlException exception)
        {
            throw new IOException($"PostgreSQL: {exception.Message}", exception);
        }
        finally
        {
            session?.Dispose();
        }
    }

    /// <summary>A ping of the session; when its connection broke, one new session and one try.</summary>
    public SingleWriterState Check()
    {
        if (_session is { } session)
        {
            try
            {
                using var ping = new NpgsqlCommand(PingSql, session) { CommandTimeout = PingSeconds };
                ping.ExecuteScalar();
                return State = SingleWriterState.Held;
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or IOException)
            {
                LastError = Describe(exception);
                // An answer later than the limit with the cancel confirmed: the backend, and the lock, are still there.
                if (session.FullState == ConnectionState.Open)
                    return State = SingleWriterState.Unanswered;
                Drop();
            }
        }
        NpgsqlConnection? fresh = null;
        try
        {
            fresh = _open();
            var (taken, _, _, pid) = TryLock(fresh);
            if (!taken)
                return State = SingleWriterState.HeldByOther;
            _session = fresh;
            SessionPid = pid;
            Generation++;
            fresh = null;
            return State = SingleWriterState.Held;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or IOException)
        {
            LastError = Describe(exception);
            return State = SingleWriterState.Unanswered;
        }
        finally
        {
            fresh?.Dispose();
        }
    }

    /// <summary>Unlocks and closes the session; a session already gone has lost the lock with it.</summary>
    public void Dispose()
    {
        if (_session is not { } session)
            return;
        try
        {
            using var unlock = new NpgsqlCommand(UnlockSql, session) { CommandTimeout = CommandSeconds };
            unlock.Parameters.AddWithValue("k", ServerKey);
            unlock.ExecuteScalar();
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or IOException)
        {
        }
        Drop();
    }

    private void Drop()
    {
        var session = _session;
        _session = null;
        SessionPid = 0;
        try
        {
            session?.Dispose();
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or IOException)
        {
        }
    }

    private static string Describe(Exception exception) =>
        exception.InnerException is { } inner ? $"{exception.GetType().Name}: {exception.Message} ({inner.GetType().Name})"
            : $"{exception.GetType().Name}: {exception.Message}";

    private static (bool Taken, string Database, string Schema, int Pid) TryLock(NpgsqlConnection session)
    {
        using var command = new NpgsqlCommand(TrySql, session) { CommandTimeout = CommandSeconds };
        command.Parameters.AddWithValue("k", ServerKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("PostgreSQL answered no row to the single-writer lock.");
        return (reader.GetBoolean(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3));
    }
}
