using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

/// <summary>The open connections of one service under an idle limit (<see cref="LoginLink"/>, <see cref="BattleLink"/>).</summary>
internal sealed class IdleLinkRegistry
{
    /// <summary>Above this many registered connections a new one keeps the service's own lifetime (bounded memory).</summary>
    public const int Capacity = 16_384;

    public static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(5);

    private sealed class Link(long id, CancellationTokenSource connection, long now)
    {
        public readonly long Id = id;
        public readonly CancellationTokenSource Connection = connection;
        public long LastRead = now;
    }

    private static readonly Func<long> SystemClock = static () => Environment.TickCount64;

    private readonly string _service;
    private readonly bool _timed;
    private readonly TimeSpan _sweepPeriod;
    private Func<long> _clock;
    private readonly ConcurrentDictionary<long, Link> _links = new();
    private readonly object _timerGate = new();
    private long _windowMilliseconds;
    private int _count;
    private Timer? _sweeper;

    public IdleLinkRegistry(string service, TimeSpan window, Func<long>? clock = null, bool timed = true,
        TimeSpan? sweepPeriod = null)
    {
        _service = service;
        _windowMilliseconds = (long)window.TotalMilliseconds;
        _clock = clock ?? SystemClock;
        _timed = timed;
        _sweepPeriod = sweepPeriod ?? SweepPeriod;
    }

    internal void UseClock(Func<long>? clock) => Volatile.Write(ref _clock, clock ?? SystemClock);

    public TimeSpan Window => TimeSpan.FromMilliseconds(Volatile.Read(ref _windowMilliseconds));

    /// <summary>Registered connections, the ended ones not yet swept included.</summary>
    public int Count => Volatile.Read(ref _count);

    internal void UseWindow(TimeSpan window) => Volatile.Write(ref _windowMilliseconds, (long)window.TotalMilliseconds);

    internal bool IsRegistered(long id, CancellationTokenSource connection) =>
        _links.TryGetValue(id, out var link) && ReferenceEquals(link.Connection, connection);

    /// <summary>At the top of each read-loop iteration.</summary>
    public void Touch(long id, CancellationTokenSource connection, bool realRead)
    {
        var now = _clock();
        if (_links.TryGetValue(id, out var known) && ReferenceEquals(known.Connection, connection))
        {
            if (realRead)
                Volatile.Write(ref known.LastRead, now);
            return;
        }
        if (!realRead)
            return;
        if (Volatile.Read(ref _count) >= Capacity)
            return;
        try
        {
            connection.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        var link = new Link(id, connection, now);
        if (_links.TryAdd(id, link))
            Interlocked.Increment(ref _count);
        else
            _links[id] = link;
        if (_timed)
            EnsureSweeper();
    }

    /// <summary>
    /// One pass: ended connections (cancelled) are forgotten; connections silent for the window are forgotten and closed on the pool.
    /// </summary>
    internal int Sweep(bool closeInline = false)
    {
        var now = _clock();
        var window = Volatile.Read(ref _windowMilliseconds);
        List<Link>? silent = null;
        foreach (var (id, link) in _links)
        {
            if (link.Connection.IsCancellationRequested)
            {
                Forget(id, link);
                continue;
            }
            if (now - Volatile.Read(ref link.LastRead) >= window && Forget(id, link))
                (silent ??= []).Add(link);
        }
        if (silent is null)
            return 0;
        foreach (var link in silent)
        {
            if (closeInline)
                Close(link);
            else
                ThreadPool.UnsafeQueueUserWorkItem(static state => state.Owner.CloseSafely(state.Link), (Owner: this, Link: link),
                    preferLocal: false);
        }
        return silent.Count;
    }

    private bool Forget(long id, Link link)
    {
        if (!_links.TryRemove(new KeyValuePair<long, Link>(id, link)))
            return false;
        Interlocked.Decrement(ref _count);
        return true;
    }

    /// <summary>Off every lock, on the pool.</summary>
    private void Close(Link link)
    {
        var window = Volatile.Read(ref _windowMilliseconds);
        if (_clock() - Volatile.Read(ref link.LastRead) < window)
        {
            if (_links.TryAdd(link.Id, link))
                Interlocked.Increment(ref _count);
            return;
        }
        if (IsRegistered(link.Id, link.Connection))
            return;
        try
        {
            link.Connection.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (link.Connection.IsCancellationRequested)
            return;
        ConsoleLog.Info($"{_service}[{link.Id}] closed: idle {window / 1000.0:0.#} s without a read from the client.");
        try
        {
            link.Connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException exception)
        {
            ConsoleLog.Warning($"{_service}[{link.Id}] idle close: {exception.InnerException?.Message ?? exception.Message}");
        }
    }

    private void CloseSafely(Link link)
    {
        try
        {
            Close(link);
        }
        catch (Exception exception)
        {
            LastChance.Warning($"{_service}[{link.Id}] idle close failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private void EnsureSweeper()
    {
        if (Volatile.Read(ref _sweeper) is not null)
            return;
        lock (_timerGate)
        {
            if (_sweeper is not null)
                return;
            using (ExecutionContext.SuppressFlow())
                _sweeper = new Timer(static state => ((IdleLinkRegistry)state!).SweepSafely(), this, _sweepPeriod, _sweepPeriod);
        }
    }

    internal void StopSweeper()
    {
        Timer? sweeper;
        lock (_timerGate)
        {
            sweeper = _sweeper;
            _sweeper = null;
        }
        sweeper?.Dispose();
    }

    private void SweepSafely()
    {
        try
        {
            Sweep();
        }
        catch (Exception exception)
        {
            LastChance.Warning($"{_service} idle sweep failed: {exception.GetType().Name}: {exception.Message}");
        }
    }
}
