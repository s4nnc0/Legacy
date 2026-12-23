using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Login;

/// <summary>
/// One account login as the history keeps it: the account (<c>accounts.id</c>), the client's address and the UTC time of its reply.
/// </summary>
internal readonly record struct LoginIpEntry(int AccountId, IPAddress Address, DateTime At);

internal interface ILoginIpHistoryStore
{
    /// <summary>Creates the table and its indexes where they are missing.</summary>
    void Ensure();

    /// <summary>Inserts the rows in one statement.</summary>
    void Insert(IReadOnlyList<LoginIpEntry> rows);

    long DeleteOlderThan(DateTime cutoff, int batch, int statements);
}

/// <summary><see cref="LoginIpHistoryTestingRule.Record"/>: the address every account login came from, kept for 30 days.</summary>
public static class LoginIpHistory
{
    /// <summary>Logins waiting for the writer at most; a login that finds the queue full is not kept (and counted).</summary>
    public const int Capacity = 4096;

    /// <summary>Rows one insert takes at most.</summary>
    public const int BatchSize = 200;

    /// <summary>Rows one deletion statement takes at most.</summary>
    public const int RetentionBatch = 1000;

    /// <summary>Deletion statements one round runs at most; the rest waits for the next round.</summary>
    public const int RetentionStatements = 100;

    /// <summary>Inserts tried for one batch before it is given up (counted and said in a line).</summary>
    public const int InsertAttempts = 3;

    /// <summary>The name of the writer's thread.</summary>
    public const string ThreadName = "login IP history";

    /// <summary>How long a row is kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    /// <summary>How often the rows older than <see cref="Keep"/> are deleted, after the first deletion at the start.</summary>
    public static readonly TimeSpan RetentionEvery = TimeSpan.FromHours(1);

    /// <summary>After a failed deletion the next one waits this long.</summary>
    public static readonly TimeSpan RetentionRetry = TimeSpan.FromMinutes(5);

    /// <summary>After a failed table check or insert the writer leaves the storage alone this long.</summary>
    public static readonly TimeSpan StorageRetry = TimeSpan.FromSeconds(30);

    /// <summary>How often the writer looks at the queue.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The writer's warning lines (a full queue, a failed call) come at most this often, with the counts since the last one.
    /// </summary>
    public static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

    /// <summary>The result field of a 01:01 reply that logs the account in.</summary>
    private const int LoginResult = 1;

    private static readonly object Gate = new();
    private static LoginIpHistoryWriter? _writer;

    /// <summary>Whether the Login read loop hands its 01:01 replies here: only after the start found record with PostgreSQL.</summary>
    public static bool Active { get; private set; }

    /// <summary>The start's line under record with PostgreSQL.</summary>
    public static string StartLine =>
        $"Login IP history: Record (every account login's address and time go into login_ip_history beside the game's tables " +
        $"and are kept {Keep.TotalDays:0} days; the Login read loop only queues, at most {Capacity} waiting; one thread of its own " +
        $"writes them in batches of {BatchSize} on a connection of its own and deletes the older rows at the start and every " +
        $"{RetentionEvery.TotalMinutes:0} min).";

    /// <summary>The town's start (ServerHost) with its storage before the persistence layers wrap it.</summary>
    public static void Start(LoginIpHistoryTestingRule rule, IGameRepository repository)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loginIpHistory must be off or record; the configuration gives {rule:D}.");
        ArgumentNullException.ThrowIfNull(repository);
        Use(null);
        if (rule == LoginIpHistoryTestingRule.Off)
            return;
        if (repository is not PostgresGameRepository postgres)
        {
            ConsoleLog.Warning($"Login IP history: record keeps the logins in PostgreSQL (storage.provider postgres); this storage " +
                $"({repository.GetType().Name}) keeps none, nothing is recorded.");
            return;
        }
        var source = postgres.CreateLoginIpHistorySource();
        var writer = new LoginIpHistoryWriter(new PostgresLoginIpHistory(source), Capacity, ConsoleLog.Info, ConsoleLog.Warning,
            Stopwatch.GetTimestamp, source);
        Use(writer);
        writer.Start();
        ConsoleLog.Info(StartLine);
    }

    /// <summary>
    /// The Login read loop's hook after its reply to a 01:01: a login (result 1) of an account is queued with the connection's address and
    /// the time.
    /// </summary>
    public static void AfterAccountLogin(LoginSessionContext session, byte[] reply, TcpClient client)
    {
        var writer = Volatile.Read(ref _writer);
        if (writer is null)
            return;
        try
        {
            if (!IsLogin(session, reply))
                return;
            var address = AddressOf(client);
            if (address is null)
            {
                writer.CountUnreadable();
                return;
            }
            writer.Offer(session.AccountId, address, DateTime.UtcNow);
        }
        catch (Exception)
        {
            writer.CountFault();
        }
    }

    /// <summary>
    /// Whether a 01:01 reply logged an account in: the reply's opcode is 01:01, its result 1, the session has the account.
    /// </summary>
    internal static bool IsLogin(LoginSessionContext? session, byte[]? reply) =>
        session is { AccountId: > 0 } && reply is { Length: >= 10 } &&
        BinaryPrimitives.ReadUInt16BigEndian(reply) == (ushort)LoginOpcode.AccountLogin &&
        BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(6, 4)) == LoginResult;

    /// <summary>The connection's peer address as the table keeps it, or null when it cannot be read.</summary>
    internal static IPAddress? AddressOf(TcpClient? client)
    {
        try
        {
            return client?.Client?.RemoteEndPoint is IPEndPoint endpoint ? Normalize(endpoint.Address) : null;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            return null;
        }
    }

    internal static IPAddress Normalize(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            return new IPAddress(address.GetAddressBytes());
        return address;
    }

    /// <summary>Installs a writer (null: none, the hook off) and stops the one before it (its thread, its data source).</summary>
    internal static void Use(LoginIpHistoryWriter? writer)
    {
        LoginIpHistoryWriter? before;
        lock (Gate)
        {
            before = _writer;
            Volatile.Write(ref _writer, writer);
            Active = writer is not null;
        }
        before?.Stop();
    }
}

/// <summary>The queue and the thread of <see cref="LoginIpHistory"/>.</summary>
internal sealed class LoginIpHistoryWriter
{
    private readonly ILoginIpHistoryStore _store;
    private readonly int _capacity;
    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private readonly Func<long> _clock;
    private readonly IDisposable? _owned;
    private readonly ConcurrentQueue<LoginIpEntry> _queue = new();
    private readonly List<LoginIpEntry> _pending = new(LoginIpHistory.BatchSize);
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;
    private int _waiting;
    private long _queued;
    private long _dropped;
    private long _unreadable;
    private long _faults;
    private long _written;
    private long _givenUp;
    private long _deleted;
    private long _droppedSaid;
    private long _unreadableSaid;
    private long _faultsSaid;
    private long _problemsUnsaid;
    private long _lastWarnAt;
    private bool _warned;
    private bool _ready;
    private int _attempts;
    private DateTime _storageAfter = DateTime.MinValue;
    private DateTime _nextRetention = DateTime.MinValue;

    public LoginIpHistoryWriter(ILoginIpHistoryStore store, int capacity, Action<string> info, Action<string> warn, Func<long> clock,
        IDisposable? owned = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(warn);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _store = store;
        _capacity = capacity;
        _info = info;
        _warn = warn;
        _clock = clock;
        _owned = owned;
    }

    /// <summary>Logins queued since the start.</summary>
    public long Queued => Interlocked.Read(ref _queued);

    /// <summary>Logins not kept because the queue was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Logins whose connection's address could not be read.</summary>
    public long Unreadable => Interlocked.Read(ref _unreadable);

    /// <summary>Logins the hook failed on.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    public long Written => Interlocked.Read(ref _written);

    /// <summary>Rows given up after <see cref="LoginIpHistory.InsertAttempts"/> failed inserts.</summary>
    public long GivenUp => Interlocked.Read(ref _givenUp);

    /// <summary>Rows the retention deleted.</summary>
    public long Deleted => Interlocked.Read(ref _deleted);

    /// <summary>Logins waiting in the queue (not those of a batch being written).</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The read loop's side: queues one login, or counts it when the queue is full.</summary>
    public bool Offer(int accountId, IPAddress address, DateTime at)
    {
        if (Interlocked.Increment(ref _waiting) > _capacity)
        {
            Interlocked.Decrement(ref _waiting);
            Interlocked.Increment(ref _dropped);
            return false;
        }
        _queue.Enqueue(new LoginIpEntry(accountId, address, at));
        Interlocked.Increment(ref _queued);
        return true;
    }

    /// <summary>A login whose connection's address could not be read.</summary>
    public void CountUnreadable() => Interlocked.Increment(ref _unreadable);

    /// <summary>A login the hook failed on.</summary>
    public void CountFault() => Interlocked.Increment(ref _faults);

    /// <summary>Starts the writer's thread (a background thread: it never keeps the process alive).</summary>
    public void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = LoginIpHistory.ThreadName };
        _thread = thread;
        thread.Start();
    }

    /// <summary>Ends the thread (at most 10 s for a call in progress) and disposes what the writer owns.</summary>
    public void Stop()
    {
        _stop.Set();
        var thread = _thread;
        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(TimeSpan.FromSeconds(10));
        _owned?.Dispose();
    }

    private void Run()
    {
        while (!_stop.IsSet)
        {
            try
            {
                Pump(DateTime.UtcNow);
            }
            catch (Exception exception)
            {
                Problem("the writer's round failed; it goes on", exception);
            }
            _stop.Wait(LoginIpHistory.Interval);
        }
    }

    /// <summary>One round: the counts to say.</summary>
    public void Pump(DateTime now)
    {
        SayCounts();
        if (now < _storageAfter)
            return;
        if (!_ready)
        {
            try
            {
                _store.Ensure();
                _ready = true;
                Say("Login IP history: the table login_ip_history is ready.");
            }
            catch (Exception exception)
            {
                _storageAfter = now + LoginIpHistory.StorageRetry;
                Problem($"the table could not be made ready (tried again in {LoginIpHistory.StorageRetry.TotalSeconds:0} s)", exception);
                return;
            }
        }
        if (now >= _nextRetention)
        {
            try
            {
                var deleted = _store.DeleteOlderThan(now - LoginIpHistory.Keep, LoginIpHistory.RetentionBatch, LoginIpHistory.RetentionStatements);
                Interlocked.Add(ref _deleted, deleted);
                _nextRetention = now + LoginIpHistory.RetentionEvery;
                if (deleted > 0)
                    Say($"Login IP history: {deleted} row(s) older than {LoginIpHistory.Keep.TotalDays:0} days deleted.");
            }
            catch (Exception exception)
            {
                _nextRetention = now + LoginIpHistory.RetentionRetry;
                Problem($"the rows older than {LoginIpHistory.Keep.TotalDays:0} days could not be deleted (tried again in " +
                    $"{LoginIpHistory.RetentionRetry.TotalMinutes:0} min)", exception);
            }
        }
        while (true)
        {
            if (_pending.Count == 0)
            {
                while (_pending.Count < LoginIpHistory.BatchSize && _queue.TryDequeue(out var entry))
                {
                    Interlocked.Decrement(ref _waiting);
                    _pending.Add(entry);
                }
            }
            if (_pending.Count == 0)
                return;
            try
            {
                _store.Insert(_pending);
                Interlocked.Add(ref _written, _pending.Count);
                _pending.Clear();
                _attempts = 0;
            }
            catch (Exception exception)
            {
                _storageAfter = now + LoginIpHistory.StorageRetry;
                if (++_attempts >= LoginIpHistory.InsertAttempts)
                {
                    Interlocked.Add(ref _givenUp, _pending.Count);
                    Problem($"{_pending.Count} login(s) could not be written in {_attempts} tries and are not kept", exception);
                    _pending.Clear();
                    _attempts = 0;
                }
                else
                {
                    Problem($"{_pending.Count} login(s) could not be written (try {_attempts} of {LoginIpHistory.InsertAttempts}, the " +
                        $"next in {LoginIpHistory.StorageRetry.TotalSeconds:0} s)", exception);
                }
                return;
            }
        }
    }

    private void SayCounts()
    {
        var dropped = Interlocked.Read(ref _dropped);
        var unreadable = Interlocked.Read(ref _unreadable);
        var faults = Interlocked.Read(ref _faults);
        if (dropped == _droppedSaid && unreadable == _unreadableSaid && faults == _faultsSaid)
            return;
        if (!TakeWarning())
            return;
        Warn($"Login IP history: {dropped - _droppedSaid} login(s) not kept because the queue was full ({_capacity} waiting), " +
            $"{unreadable - _unreadableSaid} without a readable address, {faults - _faultsSaid} failed in the hook, since the last such " +
            $"line ({dropped}, {unreadable} and {faults} since the start).");
        _droppedSaid = dropped;
        _unreadableSaid = unreadable;
        _faultsSaid = faults;
    }

    private void Problem(string what, Exception exception)
    {
        if (!TakeWarning())
        {
            _problemsUnsaid++;
            return;
        }
        var unsaid = _problemsUnsaid;
        _problemsUnsaid = 0;
        Warn($"Login IP history: {what} ({exception.GetType().Name}: {exception.Message})" +
            (unsaid > 0 ? $"; {unsaid} such line(s) not written since the last one." : "."));
    }

    // Only the writer's thread takes a warning: no lock.
    private bool TakeWarning()
    {
        var now = _clock();
        if (_warned && Stopwatch.GetElapsedTime(_lastWarnAt, now) < LoginIpHistory.WarnEvery)
            return false;
        _warned = true;
        _lastWarnAt = now;
        return true;
    }

    private void Say(string line)
    {
        try
        {
            _info(line);
        }
        catch (Exception)
        {
            // A line the console cannot take changes nothing the writer does.
        }
    }

    private void Warn(string line)
    {
        try
        {
            _warn(line);
        }
        catch (Exception)
        {
        }
    }
}
