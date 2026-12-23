using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Game;

public static class BanEnforcement
{
    /// <summary>The most banned ids one sweep reads; past it the line says so and the rest are not enforced.</summary>
    public const int BannedLimit = 100_000;

    /// <summary>The shortest and the longest period between two sweeps, in seconds.</summary>
    public const int MinSweepSeconds = 5, MaxSweepSeconds = 600;

    /// <summary>Connections one close line names at most; the rest are counted.</summary>
    public const int NamedInLine = 16;

    /// <summary>At most one refusal line in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>At most one line for a failed read in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan FailureLinePeriod = TimeSpan.FromMinutes(10);

    private static readonly object TimerGate = new();
    private static readonly object LineGate = new();
    private static readonly ConcurrentDictionary<long, Watched> GameConnections = new();
    private static readonly ConcurrentDictionary<long, Watched> BattleConnections = new();
    private static volatile BanEnforcementTestingRule _rule = BanEnforcementTestingRule.Off;
    private static volatile BanEnforcementOptions _values = new();
    private static volatile Func<int, IReadOnlyCollection<int>>? _reader;
    private static FrozenSet<int> _banned = FrozenSet<int>.Empty;
    private static ITimer? _timer;
    private static int _sweeping;
    private static long _lastLine = long.MinValue / 2;
    private static long _hidden;
    private static long _lastFailureLine = long.MinValue / 2;
    private static long _hiddenFailures;
    private static long _sweeps;
    private static long _failures;
    private static long _overlaps;
    private static long _closed;
    private static long _refusedGame;
    private static long _refusedTeleport;
    private static long _refusedBattle;

    public static BanEnforcementTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets Sweep).</summary>
    public static BanEnforcementOptions Values => _values;

    /// <summary>The first test of every hook: false under Off.</summary>
    public static bool Active => _rule == BanEnforcementTestingRule.Sweep;

    /// <summary>The banned account ids of the last sweep (empty under Off and before the first sweep).</summary>
    public static IReadOnlySet<int> Banned => Volatile.Read(ref _banned);

    /// <summary>Sweeps whose read failed (the last set kept).</summary>
    public static long Failures => Interlocked.Read(ref _failures);

    /// <summary>Connections the sweeps closed.</summary>
    public static long Closed => Interlocked.Read(ref _closed);

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    internal static Func<long> Clock { get; set; } = static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    /// <summary>
    /// The town's storage (ServerHost, before the persistence layer wraps it): a PostgreSQL storage names its banned accounts
    /// (<see cref="PostgresGameRepository.ReadBannedAccountIds"/>); any other has no ban to read.
    /// </summary>
    public static void UseStorage(object? storage) =>
        UseReader(storage is PostgresGameRepository postgres ? postgres.ReadBannedAccountIds : null);

    /// <summary>The reader of the banned account ids (null: none).</summary>
    internal static void UseReader(Func<int, IReadOnlyCollection<int>>? reader)
    {
        lock (TimerGate)
        {
            _reader = reader;
            RestartTimerLocked();
        }
    }

    /// <summary>
    /// The rule and numbers from now on; a number outside the enum, and under Sweep a period out of range, is refused; null numbers are the
    /// defaults.
    /// </summary>
    public static void Use(BanEnforcementTestingRule rule, BanEnforcementOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.banEnforcement must be off or sweep; the configuration gives {rule:D}.");
        values ??= new BanEnforcementOptions();
        if (rule == BanEnforcementTestingRule.Sweep && values.SweepSeconds is < MinSweepSeconds or > MaxSweepSeconds)
            throw new InvalidDataException($"testing.banEnforcementValues needs sweepSeconds from {MinSweepSeconds} to {MaxSweepSeconds}; " +
                $"the configuration gives {values.SweepSeconds}.");
        lock (TimerGate)
        {
            _values = values;
            _rule = rule;
            if (rule == BanEnforcementTestingRule.Off)
            {
                Volatile.Write(ref _banned, FrozenSet<int>.Empty);
                GameConnections.Clear();
                BattleConnections.Clear();
            }
            RestartTimerLocked();
        }
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        if (rule == BanEnforcementTestingRule.Off)
            return "Ban enforcement: Off (a ban takes effect at the account's next account login 01:01; a live Game or Battle " +
                "connection, its Login ticket and its Teleport, return and battle leases go on).";
        return "Ban enforcement: Sweep (" + (_reader is null
            ? "this process has no ban storage (the Battle process, or a JSON storage): it reads no ban and refuses nothing; " +
              "the town's sweep and refusals stand"
            : $"every {values.SweepSeconds} s the banned accounts are read from the storage; every Game and Battle connection of " +
              "this process whose account is banned is closed, and a banned account's Game login 00:01 (Login ticket or return " +
              "lease, answered -1), Teleport login (answered -1) and Battle probe 00:01 (unanswered) are refused; a ban or a lifted " +
              $"ban takes effect within {values.SweepSeconds} s") + ").";
    }

    /// <summary>GameService, under Sweep: the connection is watched until it ends; its account is the session's.</summary>
    public static IDisposable Watch(GameSessionContext session, CancellationTokenSource cancellation)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(cancellation);
        return Add(GameConnections, new Watched(GameConnections, "Game", session.ConnectionId, () => session.AccountId, cancellation));
    }

    /// <summary>BattleService, under Sweep: the connection is watched until it ends; its account is the admitted one.</summary>
    public static IDisposable Watch(BattleSessionContext session, CancellationTokenSource cancellation)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(cancellation);
        return Add(BattleConnections, new Watched(BattleConnections, "Battle", session.ConnectionId,
            () => session.Admission?.AccountId ?? 0, cancellation));
    }

    /// <summary>Whether the last sweep found <paramref name="accountId"/> banned (always false under Off).</summary>
    public static bool Refuses(int accountId) => accountId > 0 && Volatile.Read(ref _banned).Contains(accountId);

    /// <summary>The Game login 00:01, after its ticket or return lease admitted <paramref name="accountId"/>.</summary>
    public static bool RefusesGameLogin(long connectionId, int characterId, int accountId, bool returnLease)
    {
        if (!Refuses(accountId))
            return false;
        var refused = Interlocked.Increment(ref _refusedGame);
        Line($"Game[{connectionId}] 00:01 of character {characterId} refused: account {accountId} is banned " +
            $"({(returnLease ? "a battle's return lease" : "a Login ticket")}, answered -1; banEnforcement; {refused} since the start");
        return true;
    }

    /// <summary>The Teleport login, after its lease matched; the lease is spent.</summary>
    public static bool RefusesTeleport(long connectionId, int characterId, int accountId)
    {
        if (!Refuses(accountId))
            return false;
        var refused = Interlocked.Increment(ref _refusedTeleport);
        Line($"Game[{connectionId}] Teleport login of character {characterId} refused: account {accountId} is banned " +
            $"(banEnforcement; {refused} since the start");
        return true;
    }

    /// <summary>The Battle probe 00:01, after its lease matched; the lease is spent and the probe stays unanswered.</summary>
    public static bool RefusesBattle(long connectionId, BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (!Refuses(admission.AccountId))
            return false;
        var refused = Interlocked.Increment(ref _refusedBattle);
        Line($"Battle[{connectionId}] probe 00:01 of character {admission.CharacterId} refused: account {admission.AccountId} is " +
            $"banned (unanswered; banEnforcement; {refused} since the start");
        return true;
    }

    /// <summary>
    /// One sweep now: the banned ids read, the set replaced, the watched connections of a banned account closed outside every lock.
    /// </summary>
    internal static bool SweepOnce()
    {
        var reader = _reader;
        if (reader is null || !Active)
            return false;
        if (Interlocked.Exchange(ref _sweeping, 1) != 0)
        {
            Interlocked.Increment(ref _overlaps);
            return false;
        }
        try
        {
            IReadOnlyCollection<int> ids;
            try
            {
                ids = reader(BannedLimit);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var failures = Interlocked.Increment(ref _failures);
                if (TryFailureLine(out var hidden))
                    LastChance.GuardedLine(error: false, $"Ban enforcement: the banned accounts could not be read ({exception.GetType().Name}: " +
                        $"{exception.Message}); the {Banned.Count} of the last sweep stay (banEnforcement; {failures} failed since the start" +
                        (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
                return false;
            }
            var banned = ids.Where(id => id > 0).ToFrozenSet();
            if (!Active)
                return false;
            Volatile.Write(ref _banned, banned);
            Interlocked.Increment(ref _sweeps);
            if (ids.Count >= BannedLimit)
                LastChance.GuardedLine(error: false, $"Ban enforcement: the storage holds {BannedLimit} banned accounts or more; only the " +
                    $"first {BannedLimit} by id are enforced (banEnforcement).");
            if (banned.Count == 0)
                return true;
            var closed = new List<string>();
            Close(GameConnections, banned, closed);
            Close(BattleConnections, banned, closed);
            if (closed.Count > 0)
            {
                var total = Interlocked.Add(ref _closed, closed.Count);
                LastChance.GuardedLine(error: false, $"Ban enforcement: closed {closed.Count} connection(s) of banned accounts: " +
                    string.Join(", ", closed.Take(NamedInLine)) + (closed.Count > NamedInLine ? $" and {closed.Count - NamedInLine} more" : "") +
                    $" (banEnforcement; {banned.Count} banned; {total} closed since the start).");
            }
            return true;
        }
        finally
        {
            Volatile.Write(ref _sweeping, 0);
        }
    }

    private static IDisposable Add(ConcurrentDictionary<long, Watched> table, Watched watched)
    {
        table[watched.ConnectionId] = watched;
        return watched;
    }

    private static void Close(ConcurrentDictionary<long, Watched> table, FrozenSet<int> banned, List<string> closed)
    {
        List<Watched>? found = null;
        foreach (var (_, watched) in table)
        {
            var account = watched.Account;
            if (account > 0 && banned.Contains(account) && table.TryRemove(KeyValuePair.Create(watched.ConnectionId, watched)))
                (found ??= []).Add(watched);
        }
        if (found is null)
            return;
        foreach (var watched in found)
            if (watched.TryClose())
                closed.Add($"{watched.Port}[{watched.ConnectionId}] account {watched.Account}");
    }

    private static void RestartTimerLocked()
    {
        if (_timer is { } timer)
        {
            _timer = null;
            timer.Dispose();
        }
        if (_rule != BanEnforcementTestingRule.Sweep || _reader is null)
            return;
        var period = TimeSpan.FromSeconds(_values.SweepSeconds);
        _timer = Timers.CreateTimer(static _ => SweepFromTimer(), null, period, period);
    }

    private static void SweepFromTimer()
    {
        try
        {
            SweepOnce();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _failures);
            LastChance.GuardedLine(error: false, $"Ban enforcement sweep failed: {exception.GetType().Name}: {exception.Message} (banEnforcement).");
        }
    }

    private static void Line(string text)
    {
        var now = Clock();
        long hidden;
        lock (LineGate)
        {
            if (now - _lastLine < (long)LinePeriod.TotalMilliseconds)
            {
                _hidden++;
                return;
            }
            _lastLine = now;
            hidden = _hidden;
            _hidden = 0;
        }
        LastChance.GuardedLine(error: false, text + (hidden > 0 ? $"; {hidden} more refusals since the last line" : "") + ").");
    }

    private static bool TryFailureLine(out long hidden)
    {
        var now = Clock();
        lock (LineGate)
        {
            if (now - _lastFailureLine < (long)FailureLinePeriod.TotalMilliseconds)
            {
                _hiddenFailures++;
                hidden = 0;
                return false;
            }
            _lastFailureLine = now;
            hidden = _hiddenFailures;
            _hiddenFailures = 0;
            return true;
        }
    }

    /// <summary>One watched connection: its port, id, account (read at each sweep) and cancellation.</summary>
    private sealed class Watched(ConcurrentDictionary<long, Watched> table, string port, long connectionId, Func<int> account,
        CancellationTokenSource cancellation) : IDisposable
    {
        private int _disposed;

        public string Port => port;

        public long ConnectionId => connectionId;

        public int Account => account();

        public bool TryClose()
        {
            try
            {
                cancellation.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                // The connection ended between the sweep's look and the close.
                return false;
            }
            catch (AggregateException exception)
            {
                LastChance.GuardedLine(error: false, $"Ban enforcement: {port}[{connectionId}] close callbacks failed: " +
                    $"{exception.InnerException?.GetType().Name}: {exception.InnerException?.Message} (banEnforcement).");
                return true;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                table.TryRemove(KeyValuePair.Create(connectionId, this));
        }
    }
}
