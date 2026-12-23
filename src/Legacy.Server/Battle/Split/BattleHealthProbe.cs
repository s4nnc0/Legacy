using System.Diagnostics;
using Legacy.Server.Diagnostics;
using Legacy.Server.Runtime;

namespace Legacy.Server.Battle.Split;

public sealed class BattleHealthProbe : IBattleHealthSource, IDisposable
{
    public const string ThreadName = "battle health";
    public static readonly TimeSpan Period = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan WedgedAfter = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CountEvery = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan TallyEvery = TimeSpan.FromSeconds(5);

    private static int _threadsStarted;

    private readonly int _publicPort;
    private readonly string _drainPath;
    private readonly Func<long> _clock;
    private readonly Action<IThreadPoolWorkItem> _queue;
    private readonly Func<IReadOnlyDictionary<int, int>> _connections;
    private readonly Func<int?> _matches;
    private readonly Func<IReadOnlyCollection<int>> _listeningPorts;
    private readonly TimeSpan _period;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _quit = new(false, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly PoolItem _pool;
    private readonly WarnBudget _budget;
    private readonly LineGuard _lines = new();
    private readonly int[] _lags;
    private int _lagCount;
    private int _lagNext;
    private int _tickLagP99Ms;
    private int _accepting;
    private bool _listening;
    private int _activeMatches;
    private int _battleConnections = -1;
    private int _gcPauseMaxMs;
    private long _faults;
    private int _started;
    private int _disposed;

    public BattleHealthProbe(int publicPort, string? drainPath = null)
        : this(publicPort, drainPath ?? DrainPathFor(Environment.GetEnvironmentVariable("RUNTIME_DIRECTORY"), publicPort), null, null, null,
            null, null)
    {
    }

    internal BattleHealthProbe(int publicPort, string drainPath, Func<long>? clock, Action<IThreadPoolWorkItem>? queue,
        Func<IReadOnlyDictionary<int, int>>? connections, Func<int?>? matches, TimeSpan? period,
        Func<IReadOnlyCollection<int>>? listening = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drainPath);
        _publicPort = publicPort;
        _drainPath = drainPath;
        _clock = clock ?? Stopwatch.GetTimestamp;
        _queue = queue ?? (item => ThreadPool.UnsafeQueueUserWorkItem(item, preferLocal: false));
        _connections = connections ?? StatusFile.ConnectionsByPort;
        _matches = matches ?? RegisteredMatches();
        _listeningPorts = listening ?? SystemdNotify.ListeningPorts;
        _period = period ?? Period;
        _lags = new int[Math.Max(1, (int)(Window.Ticks / _period.Ticks))];
        _pool = new PoolItem(_clock);
        _budget = new WarnBudget(SystemdNotify.WarnEvery, Stopwatch.GetTimestamp);
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
    }

    /// <summary>The drain file this probe checks.</summary>
    public string DrainPath => _drainPath;

    public long Faults => Interlocked.Read(ref _faults);

    internal bool ThreadAlive => _thread.IsAlive;

    /// <summary>
    /// The drain file: <c>drain</c> in the first directory of <c>$RUNTIME_DIRECTORY</c> (systemd RuntimeDirectory=legacy-battle, emptied at
    /// every stop) on Linux.
    /// </summary>
    public static string DrainPathFor(string? runtimeDirectory, int publicPort)
    {
        if (!OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(runtimeDirectory))
            return Path.Combine(Path.GetFullPath(runtimeDirectory.Split(':')[0]), "drain");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.IsPathFullyQualified(local) ? local : Path.GetTempPath(), "Legacy", $"battle-{publicPort}", "drain");
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        Interlocked.Increment(ref _threadsStarted);
        _thread.Start();
        _ = TimerLoopAsync(_stop.Token);
    }

    /// <summary>The matches of this process, read every round; null: the registry's tally every <see cref="TallyEvery"/>.</summary>
    internal Func<int>? RemoteMatches { get; set; }

    /// <summary>
    /// The matches' own clocks, read every round: the 99th percentile of how late their wakes came over <see cref="Window"/> and the
    /// longest silence of a running match's clock.
    /// </summary>
    internal Func<TimeSpan, (int LagP99Ms, long SilenceMs)>? MatchClocks { get; set; }

    /// <summary>The Campaign battles of this process, read at every snapshot (a lock-free count); null: none.</summary>
    internal Func<int>? RemoteSolos { get; set; }

    private int _matchLagP99Ms;
    private long _clockSilenceMs;

    /// <summary>The longest silence of a running match's clock at the last round.</summary>
    internal long ClockSilenceMs => Interlocked.Read(ref _clockSilenceMs);

    public LinkHealth Snapshot()
    {
        var poolAge = _pool.AgeMs(out var inFlight);
        return new LinkHealth(
            PoolProbeAgeMs: poolAge,
            TickLagP99Ms: Math.Max(Volatile.Read(ref _tickLagP99Ms), Volatile.Read(ref _matchLagP99Ms)),
            Accepting: Volatile.Read(ref _accepting) != 0,
            Wedged: inFlight && poolAge > (long)WedgedAfter.TotalMilliseconds ||
                Interlocked.Read(ref _clockSilenceMs) > (long)WedgedAfter.TotalMilliseconds,
            ActiveMatches: Volatile.Read(ref _activeMatches),
            ActiveSolos: RemoteSolos?.Invoke() ?? 0,
            Outbox: 0,
            Spill: 0,
            GcPauseMaxMs: Volatile.Read(ref _gcPauseMaxMs),
            BattleConnections: Volatile.Read(ref _battleConnections),
            TickCount64: Environment.TickCount64);
    }

    /// <summary>One round of the thread: the pool item and the GC pauses always.</summary>
    internal void Step(bool counts, bool tallies = false)
    {
        Measure(() =>
        {
            _pool.AgeMs(out var inFlight);
            if (!inFlight)
                _pool.Queue(_queue);
        });
        Measure(GcPauses);
        if (MatchClocks is { } clocks)
            Measure(() =>
            {
                var (lag, silence) = clocks(Window);
                Volatile.Write(ref _matchLagP99Ms, lag);
                Interlocked.Exchange(ref _clockSilenceMs, silence);
            });
        if (RemoteMatches is { } remote)
            Measure(() => Volatile.Write(ref _activeMatches, remote()));
        if (counts)
            Measure(() =>
            {
                if (!_listening)
                    _listening = _listeningPorts().Contains(_publicPort);
                Volatile.Write(ref _accepting, _listening && !File.Exists(_drainPath) ? 1 : 0);
            });
        if (!tallies)
            return;
        if (RemoteMatches is null)
            Measure(() => Volatile.Write(ref _activeMatches, _matches() ?? -1));
        Measure(() =>
        {
            var connections = _connections();
            Volatile.Write(ref _battleConnections, connections.GetValueOrDefault(_publicPort));
        });
    }

    private void Run()
    {
        var sinceCounts = TimeSpan.MaxValue;
        var sinceTallies = TimeSpan.MaxValue;
        try
        {
            while (true)
            {
                var counts = sinceCounts >= CountEvery;
                var tallies = sinceTallies >= TallyEvery;
                Step(counts, tallies);
                sinceCounts = counts ? _period : sinceCounts + _period;
                sinceTallies = tallies ? _period : sinceTallies + _period;
                if (_quit.Wait(_period))
                    return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fault("the health thread", exception);
        }
    }

    private async Task TimerLoopAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var before = _clock();
                await Task.Delay(_period, stop).ConfigureAwait(false);
                var late = Stopwatch.GetElapsedTime(before, _clock()) - _period;
                Measure(() => RecordLag((int)Math.Clamp(late.TotalMilliseconds, 0, int.MaxValue)));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fault("the timer loop", exception);
        }
    }

    /// <summary>Keeps one wake's lateness and sets the window's 99th percentile (only the timer loop writes the window).</summary>
    internal void RecordLag(int lateMs)
    {
        _lags[_lagNext] = lateMs;
        _lagNext = (_lagNext + 1) % _lags.Length;
        _lagCount = Math.Min(_lagCount + 1, _lags.Length);
        var window = _lags.AsSpan(0, _lagCount).ToArray();
        Array.Sort(window);
        var rank = (int)Math.Ceiling(0.99 * window.Length) - 1;
        Volatile.Write(ref _tickLagP99Ms, window[Math.Clamp(rank, 0, window.Length - 1)]);
    }

    private long _lastGcIndex = -1;
    private TimeSpan _lastPauseTotal;
    private readonly long[] _pauseAt = new long[64];
    private readonly int[] _pauseMs = new int[64];
    private int _pauseNext;

    /// <summary>The pause of the last collection.</summary>
    private void GcPauses()
    {
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        var total = GC.GetTotalPauseDuration();
        var now = _clock();
        if (info.Index != _lastGcIndex && info.Index > 0)
        {
            var longest = TimeSpan.Zero;
            foreach (var pause in info.PauseDurations)
                if (pause > longest)
                    longest = pause;
            if (_lastGcIndex >= 0 && info.Index - _lastGcIndex > 1 && total - _lastPauseTotal > longest)
                longest = total - _lastPauseTotal;
            _lastGcIndex = info.Index;
            _pauseAt[_pauseNext] = now;
            _pauseMs[_pauseNext] = (int)Math.Ceiling(longest.TotalMilliseconds);
            _pauseNext = (_pauseNext + 1) % _pauseAt.Length;
        }
        var max = 0;
        for (var index = 0; index < _pauseAt.Length; index++)
            if (_pauseAt[index] != 0 && Stopwatch.GetElapsedTime(_pauseAt[index], now) <= Window && _pauseMs[index] > max)
                max = _pauseMs[index];
        Volatile.Write(ref _gcPauseMaxMs, max);
        _lastPauseTotal = total;
    }

    private void Measure(Action measurement)
    {
        try
        {
            measurement();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fault("a measurement", exception);
        }
    }

    private void Fault(string what, Exception exception)
    {
        Interlocked.Increment(ref _faults);
        if (_budget.Take(out var more))
            LineGuard.Of(ConsoleLog.Warning, _lines)($"Battle health: {what} failed ({exception.GetType().Name}: {exception.Message})" +
                (more > 0 ? $"; {more} more since the last line." : "."));
    }

    /// <summary>The matches registered for their seats (running, finishing and stuck), read as the status file reads them.</summary>
    private static Func<int?> RegisteredMatches()
    {
        var sources = new RegistrySources(null, () => new Dictionary<int, int>(), _ => { });
        return () => sources.Arena(DateTimeOffset.UtcNow) is { } arena ? arena.Running + arena.Finishing + arena.Stuck : null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        _stop.Cancel();
        if (Volatile.Read(ref _started) != 0 && _thread != Thread.CurrentThread)
            _thread.Join();
        _quit.Dispose();
        _stop.Dispose();
    }

    /// <summary>One pool item in flight at a time; its wait from queue to run is kept.</summary>
    private sealed class PoolItem(Func<long> clock) : IThreadPoolWorkItem
    {
        private long _queuedAt;
        private int _inFlight;
        private long _lastWaitMs;

        public long LastWaitMs => Interlocked.Read(ref _lastWaitMs);

        public long AgeMs(out bool inFlight)
        {
            inFlight = Volatile.Read(ref _inFlight) != 0;
            return inFlight ? (long)Stopwatch.GetElapsedTime(Interlocked.Read(ref _queuedAt), clock()).TotalMilliseconds : LastWaitMs;
        }

        public void Queue(Action<IThreadPoolWorkItem> queue)
        {
            Interlocked.Exchange(ref _queuedAt, clock());
            Volatile.Write(ref _inFlight, 1);
            queue(this);
        }

        public void Execute()
        {
            Interlocked.Exchange(ref _lastWaitMs, (long)Stopwatch.GetElapsedTime(Interlocked.Read(ref _queuedAt), clock()).TotalMilliseconds);
            Volatile.Write(ref _inFlight, 0);
        }
    }
}
