using System.Globalization;
using Legacy.Server.Diagnostics;
using Npgsql;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>What <see cref="StorageBreaker.Enter"/> let through.</summary>
internal enum BreakerPass
{
    /// <summary>The breaker is closed: the call runs as it would without it.</summary>
    Closed,

    /// <summary>The window has run out and this call is the one try; its outcome closes the breaker or opens it again.</summary>
    Probe,
}

/// <summary>The time limits of the storage's sessions under <c>testing.persistence: failFast</c>.</summary>
internal sealed record StorageTimeouts(int ConnectSeconds, int CommandSeconds, int CancelMilliseconds)
{
    /// <summary>The players' threads (Login, Game, Battle, a match's clock, a launch).</summary>
    public static readonly StorageTimeouts Players = new(3, 3, 500);

    /// <summary>Work outside the players' threads (the release of the testing arsenal at the start).</summary>
    public static readonly StorageTimeouts Elsewhere = new(10, 10, 500);

    public string Text => string.Create(CultureInfo.InvariantCulture,
        $"connect {ConnectSeconds} s, command {CommandSeconds} s, cancel wait {CancelMilliseconds / 1000.0:0.0} s");
}

/// <summary>Fail fast for the storage under <c>testing.persistence: failFast</c>.</summary>
internal sealed class StorageBreaker
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    /// <summary>A session that ends faster than this after its call started, on a connection that was open, is one session lost.</summary>
    public static readonly TimeSpan LoneLoss = TimeSpan.FromSeconds(1);

    /// <summary>Calls of the players running and none ended for this long: new calls fail at once.</summary>
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(4);

    /// <summary>The message of the refusal while the window runs.</summary>
    public const string Unavailable = "PostgreSQL: storage unavailable (a connection error less than 2 s ago; testing.persistence failFast)";

    /// <summary>The message of the refusal while calls run and none has ended for <see cref="Stall"/>.</summary>
    public const string Stalled = "PostgreSQL: storage unavailable (calls are running and none has ended for 4 s; testing.persistence failFast)";

    /// <summary>The start of Npgsql's message for a pool with every connection busy (no connection was tried).</summary>
    internal const string PoolExhausted = "The connection pool has been exhausted";

    private static readonly string[] TransientClasses = ["08", "40", "53", "57"];

    private readonly Lock _gate = new();
    private readonly Func<long> _now;
    private readonly string _place;
    private long _downUntil;
    private long _since;
    private bool _probing;
    private long _opens;
    private long _refused;
    private long _probes;
    private long _refusedAtOpen;
    private long _probesAtOpen;
    private string _lastError = "";
    private bool _lostRecently;
    private long _lostAt;
    private long _lost;
    private long _running;
    private long _busySince;
    private long _lastEnd;
    private bool _stalled;
    private long _stallSince;
    private long _refusedAtStall;
    private long _stalls;

    public StorageBreaker(string place, Func<long>? clock = null)
    {
        _place = place;
        _now = clock ?? (static () => Environment.TickCount64);
    }

    public bool IsOpen => Volatile.Read(ref _downUntil) != 0;

    /// <summary>Times the breaker opened from closed (an open window extended by another error is not counted).</summary>
    public long Opens => Interlocked.Read(ref _opens);

    /// <summary>Calls refused at once while a window ran, a try was running, or calls ran and none ended for <see cref="Stall"/>.</summary>
    public long Refused => Interlocked.Read(ref _refused);

    /// <summary>Calls let through as the try after a window.</summary>
    public long Probes => Interlocked.Read(ref _probes);

    /// <summary>Sessions the server ended that failed only their own call (the breaker stayed closed).</summary>
    public long Lost => Interlocked.Read(ref _lost);

    /// <summary>Times new calls were refused because calls ran and none ended for <see cref="Stall"/>.</summary>
    public long Stalls => Interlocked.Read(ref _stalls);

    public long Running => Volatile.Read(ref _running);

    /// <summary>The error that last opened the window, as "Type: message".</summary>
    public string LastError
    {
        get
        {
            lock (_gate)
                return _lastError;
        }
    }

    /// <summary>The breaker's part of the metrics line.</summary>
    public string State
    {
        get
        {
            long until;
            lock (_gate)
                until = _downUntil;
            var state = until == 0
                ? "closed"
                : string.Create(CultureInfo.InvariantCulture, $"OPEN ({Math.Max(0, until - _now()) / 1000.0:0.0} s left)");
            var lost = Lost;
            var stalls = Stalls;
            return $"breaker {state} opened {Opens} refused {Refused} tries {Probes}" + (lost == 0 ? "" : $" lost {lost}") +
                (stalls == 0 ? "" : $" stalled {stalls}");
        }
    }

    /// <summary>
    /// Before a storage call of a player's thread: while closed nothing (no lock taken) unless calls run and none has ended for
    /// <see cref="Stall"/>.
    /// </summary>
    public BreakerPass Enter()
    {
        if (Volatile.Read(ref _downUntil) != 0)
        {
            var refused = false;
            lock (_gate)
            {
                if (_downUntil != 0)
                {
                    if (!_probing && _now() >= _downUntil)
                    {
                        _probing = true;
                        _probes++;
                        return BreakerPass.Probe;
                    }
                    _refused++;
                    refused = true;
                }
            }
            if (refused)
                throw new IOException(Unavailable);
        }
        RefuseIfStalled();
        return BreakerPass.Closed;
    }

    public void ThrowIfRefusing()
    {
        if (Volatile.Read(ref _downUntil) != 0)
        {
            var refused = false;
            lock (_gate)
            {
                if (_downUntil != 0)
                {
                    if (!_probing && _now() >= _downUntil)
                        return;
                    _refused++;
                    refused = true;
                }
            }
            if (refused)
                throw new IOException(Unavailable);
        }
        RefuseIfStalled();
    }

    public long Begin()
    {
        var started = _now();
        while (true)
        {
            var running = Volatile.Read(ref _running);
            // The first of the running calls: a stall is counted from here, not from the last call before an idle time.
            if (running == 0)
                Volatile.Write(ref _busySince, _now());
            if (Interlocked.CompareExchange(ref _running, running + 1, running) == running)
                return started;
        }
    }

    /// <summary>The call's storage work ended, returned or thrown.</summary>
    public void End()
    {
        Volatile.Write(ref _lastEnd, _now());
        Interlocked.Decrement(ref _running);
        if (Volatile.Read(ref _stalled))
            EndStall();
    }

    /// <summary>After a call returned: the try closes the breaker.</summary>
    public void Succeeded(BreakerPass pass)
    {
        if (pass == BreakerPass.Probe)
            Close();
    }

    /// <summary>After a call threw.</summary>
    public bool Failed(BreakerPass pass, Exception exception, bool opened, bool broken, long elapsed = long.MaxValue)
    {
        if (!OpensBreaker(exception, opened, broken))
        {
            if (pass == BreakerPass.Probe)
            {
                if (opened)
                    Close();
                else
                    Extend();
            }
            return false;
        }
        if (pass == BreakerPass.Closed && opened && elapsed < (long)LoneLoss.TotalMilliseconds && EndsOneSession(exception) &&
            FirstLoss())
            return false;
        Open(pass, exception);
        return true;
    }

    public static bool OpensBreaker(Exception exception, bool opened, bool broken) => exception switch
    {
        PostgresException postgres => postgres.SqlState.StartsWith("08", StringComparison.Ordinal) ||
                                      postgres.SqlState.StartsWith("53", StringComparison.Ordinal) ||
                                      postgres.SqlState.StartsWith("57P", StringComparison.Ordinal),
        NpgsqlException npgsql when npgsql.Message.StartsWith(PoolExhausted, StringComparison.Ordinal) => false,
        NpgsqlException or TimeoutException => !opened || broken,
        _ => false,
    };

    /// <summary>
    /// An error that ends the one session it came on while the server still answered: PostgreSQL ending it (57P, 08) or the stream closing
    /// under it.
    /// </summary>
    public static bool EndsOneSession(Exception exception) => exception switch
    {
        PostgresException postgres => postgres.SqlState.StartsWith("57P", StringComparison.Ordinal) ||
                                      postgres.SqlState.StartsWith("08", StringComparison.Ordinal),
        NpgsqlException npgsql => npgsql.InnerException is not TimeoutException,
        _ => false,
    };

    /// <summary>Whether a storage error may go away by itself, so a keyed write may be tried again.</summary>
    public static bool IsTransient(Exception exception)
    {
        var inner = exception is IOException { InnerException: { } wrapped and not IOException } ? wrapped : exception;
        return inner switch
        {
            PostgresException postgres => postgres.SqlState == "55P03" ||
                                          TransientClasses.Any(code => postgres.SqlState.StartsWith(code, StringComparison.Ordinal)),
            NpgsqlException or TimeoutException or IOException => true,
            _ => false,
        };
    }

    /// <summary>
    /// Runs the breaker's part of a failed storage call and hands the error back unchanged, for an exception filter that sees the
    /// connection before it is disposed.
    /// </summary>
    public static Exception Saw(StorageBreaker? breaker, BreakerPass pass, Exception exception, NpgsqlConnection? connection,
        long? started = null)
    {
        if (breaker is null)
            return exception;
        var broken = connection is not null && (connection.FullState & System.Data.ConnectionState.Broken) != 0;
        breaker.Failed(pass, exception, connection is not null, broken, started is { } at ? breaker._now() - at : long.MaxValue);
        return exception;
    }

    /// <summary>
    /// A lone session end while closed: the first within <see cref="Window"/> is counted and keeps the breaker closed (true).
    /// </summary>
    private bool FirstLoss()
    {
        lock (_gate)
        {
            if (_downUntil != 0)
                return false;
            var now = _now();
            if (_lostRecently && now - _lostAt < (long)Window.TotalMilliseconds)
                return false;
            _lostRecently = true;
            _lostAt = now;
            _lost++;
            return true;
        }
    }

    /// <summary>
    /// Refuses a new call while calls of the players run and none has ended for <see cref="Stall"/>, with one warning per stall.
    /// </summary>
    private void RefuseIfStalled()
    {
        var running = Volatile.Read(ref _running);
        if (running == 0)
            return;
        var now = _now();
        var stall = (long)Stall.TotalMilliseconds;
        if (now - Volatile.Read(ref _busySince) < stall || now - Volatile.Read(ref _lastEnd) < stall)
            return;
        bool first;
        lock (_gate)
        {
            _refused++;
            first = !_stalled;
            if (first)
            {
                _stalled = true;
                _stalls++;
                _stallSince = now;
                _refusedAtStall = _refused - 1;
            }
        }
        if (first)
            ConsoleLog.Warning($"Storage: {_place}: {running} calls of the players are running and none has ended for " +
                $"{Stall.TotalSeconds:0} s; every new call fails at once until one ends.");
        throw new IOException(Stalled);
    }

    private void EndStall()
    {
        long seconds, refused;
        lock (_gate)
        {
            if (!_stalled)
                return;
            _stalled = false;
            seconds = (_now() - _stallSince) / 1000;
            refused = _refused - _refusedAtStall;
        }
        ConsoleLog.Info($"Storage: {_place}: a call of the players ended again after {seconds} s; {refused} calls failed at " +
            "once meanwhile.");
    }

    /// <summary>The try had no connection (every pooled one busy): the window runs 2 s more, quietly, and the next call tries.</summary>
    private void Extend()
    {
        lock (_gate)
        {
            if (_downUntil == 0)
                return;
            _downUntil = Math.Max(1, _now() + (long)Window.TotalMilliseconds);
            _probing = false;
        }
    }

    private void Open(BreakerPass pass, Exception exception)
    {
        bool first;
        lock (_gate)
        {
            var now = _now();
            first = _downUntil == 0;
            if (first)
            {
                _opens++;
                _since = now;
                _refusedAtOpen = _refused;
                _probesAtOpen = _probes;
            }
            _downUntil = Math.Max(1, now + (long)Window.TotalMilliseconds);
            if (pass == BreakerPass.Probe)
                _probing = false;
            _lostRecently = false;
            _lastError = Describe(exception);
        }
        if (first)
            ConsoleLog.Warning($"Storage: {_place} connection error ({Describe(exception)}); every storage call of the players " +
                "fails at once for 2 s, then one call tries again.");
    }

    private void Close()
    {
        long seconds, refused, probes;
        lock (_gate)
        {
            if (_downUntil == 0)
                return;
            _downUntil = 0;
            _probing = false;
            _lostRecently = false;
            seconds = (_now() - _since) / 1000;
            refused = _refused - _refusedAtOpen;
            probes = _probes - _probesAtOpen;
        }
        ConsoleLog.Info($"Storage: {_place} answers again after {seconds} s; {refused} calls failed at once meanwhile, " +
            $"{probes} tries.");
    }

    private static string Describe(Exception exception) =>
        $"{exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}";
}
