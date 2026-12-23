using System.Collections.Concurrent;
using System.Diagnostics;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Persistence;

public static class CharacterRecordWarmer
{
    /// <summary>A slot read within this span is kept warm; one read longer ago is left to age as under Cached.</summary>
    public static readonly TimeSpan KeepWarm = TimeSpan.FromMinutes(3);

    /// <summary>An entry this close to <see cref="CharacterRecordCache.MaxAge"/> is read again.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan ScanPeriod = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ReportPeriod = TimeSpan.FromSeconds(10);

    /// <summary>No warm read for this span after a warm read whose storage read failed.</summary>
    public static readonly TimeSpan FailurePause = TimeSpan.FromSeconds(5);

    /// <summary>The span between two reports, read at every turn of the thread.</summary>
    internal static TimeSpan ReportEvery
    {
        get => TimeSpan.FromTicks(Volatile.Read(ref _reportEvery));
        set => Volatile.Write(ref _reportEvery, value.Ticks);
    }

    private static long _reportEvery = ReportPeriod.Ticks;

    /// <summary>The pause after a failed warm read, read at every failure.</summary>
    internal static TimeSpan PauseAfterFailure
    {
        get => TimeSpan.FromTicks(Volatile.Read(ref _pauseAfterFailure));
        set => Volatile.Write(ref _pauseAfterFailure, value.Ticks);
    }

    private static long _pauseAfterFailure = FailurePause.Ticks;

    /// <summary>True: the thread's periodic scan is skipped; queued reads still run.</summary>
    internal static bool ScanPaused
    {
        get => Volatile.Read(ref _scanPaused);
        set => Volatile.Write(ref _scanPaused, value);
    }

    private static bool _scanPaused;
    public const int QueueCapacity = 4096;
    public const int MaximumCaches = 64;

    private readonly record struct Item(CharacterRecordCache Cache, int CharacterId);

    /// <summary>One run of the thread and its stop signal.</summary>
    private sealed class Runner
    {
        public readonly CancellationTokenSource Stopping = new();
        public readonly Thread Thread;

        public Runner() => Thread = new Thread(() => Run(Stopping.Token)) { IsBackground = true, Name = "Read model warmer" };
    }

    private static readonly BlockingCollection<Item> Queue = new(new ConcurrentQueue<Item>(), QueueCapacity);
    private static readonly List<WeakReference<CharacterRecordCache>> Caches = [];
    private static readonly object CachesGate = new();
    private static readonly object StartGate = new();
    private static Runner? _runner;
    private static long _pausedUntil;
    private static long _reads, _drops, _failures, _unregistered, _reportedDrops, _reportedFailures, _reportedUnregistered,
        _enqueued, _turns, _reportsWritten, _registrations, _starts, _released, _pauses;
    private static string? _lastFailure;

    /// <summary>Warm reads made since the start.</summary>
    public static long Reads => Interlocked.Read(ref _reads);

    /// <summary>Warm reads dropped because the queue was full.</summary>
    public static long Drops => Interlocked.Read(ref _drops);

    /// <summary>Warm reads whose storage read threw, and faults of the queuing or of the thread's loop.</summary>
    public static long Failures => Interlocked.Read(ref _failures);

    /// <summary>Queued warm reads now.</summary>
    public static int Queued => Queue.Count;

    /// <summary>Read models ever registered for the scan.</summary>
    internal static long Registrations => Interlocked.Read(ref _registrations);

    /// <summary>Threads ever started.</summary>
    internal static long Starts => Interlocked.Read(ref _starts);

    /// <summary>Queued reads let go by <see cref="Stop"/>.</summary>
    internal static long Released => Interlocked.Read(ref _released);

    /// <summary>What the thread does now: 1 waits for the queue, 2 reads, 3 scans, 4 reports, 5 pauses, 0 between.</summary>
    internal static int State => Volatile.Read(ref _state);

    private static int _state;

    /// <summary>Whether the warmer's thread runs.</summary>
    internal static bool Running => Volatile.Read(ref _runner)?.Thread.IsAlive ?? false;

    private static Thread? _lastThread;

    /// <summary>Starts the thread unless it runs.</summary>
    public static void Start()
    {
        lock (StartGate)
        {
            if (_runner is not null)
                return;
            var runner = new Runner();
            runner.Thread.Start();
            Volatile.Write(ref _runner, runner);
            Volatile.Write(ref _lastThread, runner.Thread);
            Interlocked.Increment(ref _starts);
        }
    }

    /// <summary>
    /// Ends the thread (it finishes the read it makes, at most two seconds are waited for it) and lets go of the queued reads; called by
    /// the rule after <see cref="CharacterRecordCache.Warming"/> is cleared.
    /// </summary>
    public static void Stop()
    {
        Runner? runner;
        lock (StartGate)
        {
            runner = _runner;
            Volatile.Write(ref _runner, null);
        }
        if (runner is null)
            return;
        runner.Stopping.Cancel();
        if (Thread.CurrentThread != runner.Thread)
            runner.Thread.Join(TimeSpan.FromSeconds(2));
        while (Queue.TryTake(out var item))
        {
            item.Cache.ForgetWarm(item.CharacterId);
            Interlocked.Increment(ref _released);
        }
        // What the ended thread had not reported yet is reported here; a thread still in its last read reports nothing more.
        if (!runner.Thread.IsAlive)
            Report();
    }

    internal static Action? FaultHook { get; set; }

    /// <summary>Queues one warm read without waiting; false when the queue is full (counted).</summary>
    internal static bool TryQueue(CharacterRecordCache cache, int characterId)
    {
        FaultHook?.Invoke();
        if (Queue.TryAdd(new Item(cache, characterId)))
        {
            Interlocked.Increment(ref _enqueued);
            return true;
        }
        Interlocked.Increment(ref _drops);
        LockProbe.Count(LockProbe.Tally.RecordWarmDrops);
        return false;
    }

    /// <summary>A read model the periodic scan asks for aging entries.</summary>
    internal static void Register(CharacterRecordCache cache)
    {
        FaultHook?.Invoke();
        lock (CachesGate)
        {
            if (Caches.Count >= MaximumCaches)
                Caches.RemoveAll(reference => !reference.TryGetTarget(out _));
            if (Caches.Count >= MaximumCaches)
            {
                Caches.RemoveAt(0);
                Interlocked.Increment(ref _unregistered);
            }
            Caches.Add(new WeakReference<CharacterRecordCache>(cache));
        }
        Interlocked.Increment(ref _registrations);
    }

    private static void Run(CancellationToken stopping)
    {
        var scanTicks = (long)(ScanPeriod.TotalSeconds * Stopwatch.Frequency);
        var lastScan = Stopwatch.GetTimestamp();
        var lastReport = lastScan;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                Interlocked.Increment(ref _turns);
                var now = Stopwatch.GetTimestamp();
                var pausedFor = Volatile.Read(ref _pausedUntil) - now;
                if (pausedFor > 0)
                {
                    Volatile.Write(ref _state, 5);
                    stopping.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Clamp(pausedFor * 1000 / Stopwatch.Frequency, 1, 250)));
                }
                else
                {
                    Volatile.Write(ref _state, 1);
                    if (Queue.TryTake(out var item, 250, stopping))
                    {
                        Volatile.Write(ref _state, 2);
                        Warm(item);
                    }
                }
                now = Stopwatch.GetTimestamp();
                if (now - lastScan >= scanTicks && Volatile.Read(ref _pausedUntil) - now <= 0)
                {
                    lastScan = now;
                    Volatile.Write(ref _state, 3);
                    if (CharacterRecordCache.Warming && !ScanPaused)
                        Scan();
                }
                if (now - lastReport >= (long)(ReportEvery.TotalSeconds * Stopwatch.Frequency))
                {
                    lastReport = now;
                    Volatile.Write(ref _state, 4);
                    Report();
                }
                Volatile.Write(ref _state, 0);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // The loop itself must go on: a fault here is counted as a failure and reported with the next report.
                Failed(exception);
            }
        }
        Volatile.Write(ref _state, 0);
    }

    private static void Warm(Item item)
    {
        if (!CharacterRecordCache.Warming)
        {
            item.Cache.ForgetWarm(item.CharacterId);
            return;
        }
        try
        {
            if (item.Cache.Warm(item.CharacterId))
                Interlocked.Increment(ref _reads);
        }
        catch (Exception exception)
        {
            // The pause first, then the count, so whoever sees the count also sees the pause.
            Volatile.Write(ref _pausedUntil, Stopwatch.GetTimestamp() + (long)(PauseAfterFailure.TotalSeconds * Stopwatch.Frequency));
            Interlocked.Increment(ref _pauses);
            Failed(exception);
            LockProbe.Count(LockProbe.Tally.RecordWarmFailures);
        }
    }

    /// <summary>
    /// A fault counted for the next report: the text first, then the count, so a report that sees the count also sees this failure's text.
    /// </summary>
    internal static void Failed(Exception exception)
    {
        Volatile.Write(ref _lastFailure, $"{exception.GetType().Name}: {exception.Message}");
        Interlocked.Increment(ref _failures);
    }

    private static void Scan()
    {
        CharacterRecordCache[] caches;
        lock (CachesGate)
        {
            Caches.RemoveAll(reference => !reference.TryGetTarget(out _));
            caches = [.. Caches.Select(reference => reference.TryGetTarget(out var cache) ? cache : null).OfType<CharacterRecordCache>()];
        }
        foreach (var cache in caches)
        {
            try
            {
                cache.ScanForWarm();
            }
            catch (Exception exception)
            {
                Failed(exception);
            }
        }
    }

    /// <summary>One line when reads failed, were dropped or a read model could not be registered since the last report.</summary>
    private static void Report()
    {
        var failures = Interlocked.Read(ref _failures);
        var drops = Interlocked.Read(ref _drops);
        var unregistered = Interlocked.Read(ref _unregistered);
        if (failures == _reportedFailures && drops == _reportedDrops && unregistered == _reportedUnregistered)
            return;
        ConsoleLog.Warning($"Read model warm: {failures - _reportedFailures} read(s) failed" +
            (failures != _reportedFailures ? $" (last: {Volatile.Read(ref _lastFailure)}; warm reads wait {PauseAfterFailure.TotalSeconds:0.#} s after each)" : "") +
            $", {drops - _reportedDrops} dropped (queue of {QueueCapacity} full), {unregistered - _reportedUnregistered} read model(s) " +
            $"no longer scanned (more than {MaximumCaches}); since the start {failures} failed, {drops} dropped, {Reads} read. " +
            "The requests for those characters read them as under cached.");
        _reportedFailures = failures;
        _reportedDrops = drops;
        _reportedUnregistered = unregistered;
        Interlocked.Increment(ref _reportsWritten);
    }
}
