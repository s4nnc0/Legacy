using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime;
using System.Text;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

public sealed class RuntimeProbe : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(10);

    /// <summary>The fields of a window line, in their order.</summary>
    public static readonly IReadOnlyList<string> WindowKeys =
    [
        "windowMs",
        "dispatchN", "dispatchP50Ms", "dispatchP99Ms", "dispatchMaxMs", "dispatchStartedMaxMs", "dispatchPendingMs", "dispatchStalls",
        "ioN", "ioP50Ms", "ioP99Ms", "ioMaxMs", "ioStartedMaxMs", "ioPendingMs", "ioStalls",
        "tickLateMaxMs", "poolThreads", "poolThreadsDelta", "poolPending", "poolCompleted", "goalRaises", "starvation",
        "poolGoalMax", "lockContention", "gen0", "gen1", "gen2", "gcPauseMs", "gcPauseMaxMs", "gcSuspensions", "allocMiB",
        "cpuCores", "cores", "logDropped", "rtEvents",
    ];

    private static readonly string[] DispatchKeys =
        ["dispatchN", "dispatchP50Ms", "dispatchP99Ms", "dispatchMaxMs", "dispatchStartedMaxMs", "dispatchPendingMs", "dispatchStalls"];

    private static readonly string[] IoKeys = ["ioN", "ioP50Ms", "ioP99Ms", "ioMaxMs", "ioStartedMaxMs", "ioPendingMs", "ioStalls"];

    private static readonly object Gate = new();
    private static RuntimeProbe? _installed;
    private static int _samplersStarted;
    private static int _listenersCreated;
    private static int _listenersAlive;
    private static int _loopbacksOpen;

    private readonly long _intervalTicks;
    private readonly long _windowTicks;
    private readonly string _prefix;
    private readonly string _intervalText;
    private readonly string _windowText;
    private readonly Action<string> _sink;
    private readonly Thread _sampler;
    private readonly ManualResetEventSlim _stop = new(false, 0);
    private readonly Hop _dispatch;
    private readonly Hop _ioHop;
    private readonly PoolItem _item;
    private readonly StringBuilder _line = new(1024);
    private RuntimeEvents? _events;
    private Loopback? _io;
    private string? _ioFailure;
    private Task _ioReceiving = Task.CompletedTask;
    private int _started;
    private int _disposed;

    // The probe thread's own window state.
    private long _tickLateMax;
    private Snapshot _baseline;

    internal RuntimeProbe(TimeSpan window, TimeSpan interval, Action<string> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (interval <= TimeSpan.Zero || window < interval)
            throw new ArgumentOutOfRangeException(nameof(window), "The window must hold at least one interval.");
        _intervalTicks = ToTicks(interval);
        _windowTicks = ToTicks(window);
        _intervalText = interval.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "ms";
        _windowText = window.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "s";
        _prefix = "Runtime probe " + _windowText + ": ";
        _sink = sink;
        var capacity = checked((int)(window.Ticks / interval.Ticks) + 8);
        _dispatch = new Hop(capacity, _intervalTicks / 2);
        _ioHop = new Hop(capacity, _intervalTicks / 2);
        _item = new PoolItem(_dispatch);
        _sampler = new Thread(Sample) { IsBackground = true, Name = "Runtime probe" };
    }

    /// <summary>The rule the server runs with (testing.runtimeProbe).</summary>
    public static RuntimeProbeTestingRule Rule { get; private set; } = RuntimeProbeTestingRule.Off;

    /// <summary>The running probe under <see cref="RuntimeProbeTestingRule.Log"/>; null under Off.</summary>
    internal static RuntimeProbe? Installed
    {
        get
        {
            lock (Gate)
                return _installed;
        }
    }

    /// <summary>Probe threads ever started in this process.</summary>
    internal static int SamplersStarted => Volatile.Read(ref _samplersStarted);

    /// <summary>Whether the probe thread runs.</summary>
    internal bool SamplerAlive => _sampler.IsAlive;

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Every callback the runtime made into this probe's listener, also after its Dispose (0 without one).</summary>
    internal long ListenerCallbacks => _events?.Delivered ?? 0;

    /// <summary>The loopback pair's receive loop; completed when the pair is closed or was never opened.</summary>
    internal Task IoReceiving => _ioReceiving;

    public static void Use(RuntimeProbeTestingRule rule) => Use(rule, DefaultWindow, DefaultInterval, null);

    /// <summary>Log starts one probe (a second Log keeps a running one); Off stops and disposes it.</summary>
    internal static void Use(RuntimeProbeTestingRule rule, TimeSpan window, TimeSpan interval, Action<string>? sink)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.runtimeProbe has an unknown value ({(int)rule}).");
        RuntimeProbe? stopped = null;
        lock (Gate)
        {
            if (rule == RuntimeProbeTestingRule.Log)
            {
                if (_installed is null || _installed.IsDisposed)
                {
                    var probe = new RuntimeProbe(window, interval, sink ?? ConsoleLog.Info);
                    try
                    {
                        probe.Start();
                    }
                    catch
                    {
                        probe.Dispose();
                        throw;
                    }
                    _installed = probe;
                }
            }
            else if (_installed is not null)
            {
                stopped = _installed;
                _installed = null;
            }
            Rule = rule;
        }
        // The thread is joined outside the gate.
        stopped?.Dispose();
    }

    /// <summary>Starts the listener, the loopback pair and the probe thread; the start line is written by the probe thread.</summary>
    internal void Start()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        _events = new RuntimeEvents();
        var io = Loopback.Connect(_ioHop, out _ioFailure);
        if (io is not null)
        {
            _ioReceiving = io.Receiving;
            Volatile.Write(ref _io, io);
        }
        Interlocked.Increment(ref _samplersStarted);
        _sampler.Start();
    }

    /// <summary>
    /// Stops the probe thread (joined, at most 2 s), closes the loopback pair and disposes the listener; a queued pool item still runs
    /// once.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _stop.Set();
        if (_sampler.IsAlive && Thread.CurrentThread != _sampler)
            _sampler.Join(TimeSpan.FromSeconds(2));
        Interlocked.Exchange(ref _io, null)?.Dispose();
        _events?.Dispose();
    }

    internal static long Following(long scheduled, long now, long interval)
    {
        var next = scheduled + interval;
        return next > now ? next : now + interval;
    }

    /// <summary>Nearest rank of an ascending span; 0 when empty.</summary>
    internal static long Percentile(ReadOnlySpan<long> sorted, double fraction)
    {
        if (sorted.IsEmpty)
            return 0;
        var rank = (int)Math.Ceiling(fraction * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    private void Sample()
    {
        try
        {
            Emit(StartLine());
            if (_ioFailure is not null)
                Emit("Runtime probe io: no loopback pair (" + _ioFailure + "); the io fields stay 0.");
            var now = Stopwatch.GetTimestamp();
            _baseline = Snapshot.Take(now);
            var next = now + _intervalTicks;
            var windowEnd = now + _windowTicks;
            while (true)
            {
                var wait = next - Stopwatch.GetTimestamp();
                if (wait > 0 && _stop.Wait((int)Math.Max(1, (wait * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency)))
                    break;
                if (_stop.IsSet)
                    break;
                now = Stopwatch.GetTimestamp();
                _tickLateMax = Math.Max(_tickLateMax, now - next);
                next = Following(next, now, _intervalTicks);
                Tick(now);
                if (now >= windowEnd)
                {
                    Emit(Close(now));
                    windowEnd = now + _windowTicks;
                    // The sink's time is not lateness of the thread, and the next item still waits a full interval.
                    next = Stopwatch.GetTimestamp() + _intervalTicks;
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A fault of the probe must not end the process; it stops measuring and says so once.
            Emit("Runtime probe stopped: " + exception.GetType().Name + ": " + exception.Message);
        }
    }

    /// <summary>
    /// Each hop takes its started item's wait, or counts the stall of the one still in flight; a free hop sends the next.
    /// </summary>
    private void Tick(long now)
    {
        if (_dispatch.Free(now))
        {
            _dispatch.Stamp(Stopwatch.GetTimestamp());
            ThreadPool.UnsafeQueueUserWorkItem(_item, preferLocal: false);
        }
        var io = Volatile.Read(ref _io);
        if (io is null)
            return;
        if (!io.IsOpen)
        {
            DropIo(io);
            return;
        }
        if (!_ioHop.Free(now))
            return;
        _ioHop.Stamp(Stopwatch.GetTimestamp());
        if (!io.Send())
            DropIo(io);
    }

    private void DropIo(Loopback io)
    {
        _ioHop.Abandon();
        if (Interlocked.CompareExchange(ref _io, null, io) != io)
            return;
        io.Dispose();
        Emit("Runtime probe io: the loopback pair closed; the io fields stay 0.");
    }

    private string Close(long now)
    {
        var current = Snapshot.Take(now);
        var before = _baseline;
        var dispatch = _dispatch.Close(now);
        var io = _ioHop.Close(now);
        var events = _events?.TakeWindow() ?? default;
        var wall = Math.Max(1, current.At - before.At);

        var line = _line.Clear().Append(_prefix);
        Field(line, "windowMs", Ms(wall));
        Hops(line, DispatchKeys, dispatch);
        Hops(line, IoKeys, io);
        Field(line, "tickLateMaxMs", Ms(Math.Max(0, _tickLateMax)));
        Field(line, "poolThreads", current.PoolThreads);
        Field(line, "poolThreadsDelta", current.PoolThreads - before.PoolThreads);
        Field(line, "poolPending", current.PoolPending);
        Field(line, "poolCompleted", current.PoolCompleted - before.PoolCompleted);
        Field(line, "goalRaises", events.GoalRaises);
        Field(line, "starvation", events.Starvation);
        Field(line, "poolGoalMax", events.GoalMax);
        Field(line, "lockContention", current.LockContention - before.LockContention);
        Field(line, "gen0", current.Gen0 - before.Gen0);
        Field(line, "gen1", current.Gen1 - before.Gen1);
        Field(line, "gen2", current.Gen2 - before.Gen2);
        Field(line, "gcPauseMs", (current.GcPause - before.GcPause).TotalMilliseconds);
        Field(line, "gcPauseMaxMs", events.PauseMax / (double)TimeSpan.TicksPerMillisecond);
        Field(line, "gcSuspensions", events.Suspensions);
        Field(line, "allocMiB", (current.Allocated - before.Allocated) / (1024.0 * 1024.0));
        Field(line, "cpuCores", (current.Cpu - before.Cpu).Ticks / (double)TimeSpan.TicksPerSecond / (wall / (double)Stopwatch.Frequency), "0.000");
        Field(line, "cores", Environment.ProcessorCount);
        Field(line, "logDropped", current.LogDropped - before.LogDropped);
        Field(line, "rtEvents", events.Received);
        line.Length--;

        _baseline = current;
        _tickLateMax = 0;
        return line.ToString();
    }

    private static void Hops(StringBuilder line, string[] keys, HopWindow hop)
    {
        Field(line, keys[0], hop.Samples);
        Field(line, keys[1], Ms(hop.P50));
        Field(line, keys[2], Ms(hop.P99));
        Field(line, keys[3], Ms(hop.Max));
        Field(line, keys[4], Ms(hop.StartedMax));
        Field(line, keys[5], Ms(hop.Pending));
        Field(line, keys[6], hop.Stalls);
    }

    private string StartLine()
    {
        ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
        ThreadPool.GetMaxThreads(out var maxWorkers, out var maxIo);
        var gc = GC.GetConfigurationVariables();
        var debuggable = typeof(RuntimeProbe).Assembly.GetCustomAttribute<DebuggableAttribute>();
#if DEBUG
        const string build = "Debug";
#else
        const string build = "Release";
#endif
        return string.Create(CultureInfo.InvariantCulture,
            $"Runtime probe start: interval={_intervalText} window={_windowText} gc={(GCSettings.IsServerGC ? "server" : "workstation")} " +
            $"concurrent={Value(gc, "ConcurrentGC")} latency={GCSettings.LatencyMode} heaps={Value(gc, "HeapCount")} " +
            $"dynamicAdaptation={Value(gc, "GCDynamicAdaptationMode")} minWorkers={minWorkers} minIo={minIo} maxWorkers={maxWorkers} " +
            $"maxIo={maxIo} cores={Environment.ProcessorCount} build={build} jitOptimized={!(debuggable?.IsJITOptimizerDisabled ?? false)} " +
            $"listener={(_events is null ? "none" : "gc+threading")} io={(Volatile.Read(ref _io) is null ? "none" : "tcp-loopback")} " +
            $"runtime={Environment.Version}");
    }

    private static string Value(IReadOnlyDictionary<string, object> variables, string name) =>
        variables.TryGetValue(name, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "unknown";

    private void Emit(string line)
    {
        try
        {
            _sink(line);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A sink that throws loses the line; the probe goes on.
        }
    }

    private static double Ms(long stopwatchTicks) => stopwatchTicks * 1000.0 / Stopwatch.Frequency;

    private static long ToTicks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    private static void Field(StringBuilder line, string key, long value) =>
        line.Append(key).Append('=').Append(value).Append(' ');

    private static void Field(StringBuilder line, string key, double value, string format = "0.00") =>
        line.Append(key).Append('=').Append(value.ToString(format, CultureInfo.InvariantCulture)).Append(' ');

    /// <summary>One timed hop with one item in flight.</summary>
    internal sealed class Hop
    {
        private readonly long[] _samples;
        private readonly long _stallAfter;

        private long _queuedAt;
        private long _lastWait;

        private bool _inFlight;
        private int _count;
        private long _startedMax;
        private long _pendingMax;
        private int _stalls;

        internal Hop(int capacity, long stallAfter)
        {
            _samples = new long[capacity];
            _stallAfter = stallAfter;
        }

        /// <summary>True when no item is in flight.</summary>
        internal bool Free(long now)
        {
            if (!_inFlight)
                return true;
            var queued = Volatile.Read(ref _queuedAt);
            if (queued != 0)
            {
                var age = now - queued;
                _pendingMax = Math.Max(_pendingMax, age);
                if (age >= _stallAfter)
                {
                    _stalls++;
                    Add(age);
                }
                return false;
            }
            var wait = Math.Max(0, Volatile.Read(ref _lastWait));
            _startedMax = Math.Max(_startedMax, wait);
            Add(wait);
            _inFlight = false;
            return true;
        }

        internal void Stamp(long at)
        {
            _inFlight = true;
            Volatile.Write(ref _queuedAt, at);
        }

        /// <summary>From the item, at its start.</summary>
        internal void Started(long at)
        {
            Volatile.Write(ref _lastWait, at - Volatile.Read(ref _queuedAt));
            Volatile.Write(ref _queuedAt, 0);
        }

        /// <summary>The item will not start (its channel closed).</summary>
        internal void Abandon()
        {
            _inFlight = false;
            Volatile.Write(ref _queuedAt, 0);
        }

        /// <summary>The window's figures.</summary>
        internal HopWindow Close(long now)
        {
            var samples = _samples.AsSpan(0, _count);
            samples.Sort();
            var queued = _inFlight ? Volatile.Read(ref _queuedAt) : 0;
            var pending = queued != 0 ? Math.Max(0, now - queued) : 0;
            var max = Math.Max(samples.IsEmpty ? 0 : samples[^1], Math.Max(_pendingMax, pending));
            var window = new HopWindow(_count, Percentile(samples, 0.50), Percentile(samples, 0.99), max, _startedMax, pending, _stalls);
            _count = 0;
            _startedMax = 0;
            _pendingMax = 0;
            _stalls = 0;
            return window;
        }

        private void Add(long sample)
        {
            if (_count < _samples.Length)
                _samples[_count++] = sample;
        }
    }

    /// <summary>One window of a hop.</summary>
    internal readonly record struct HopWindow(int Samples, long P50, long P99, long Max, long StartedMax, long Pending, int Stalls);

    /// <summary>The dispatch hop's pool item; one instance, queued again only after it started.</summary>
    private sealed class PoolItem(Hop hop) : IThreadPoolWorkItem
    {
        public void Execute() => hop.Started(Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// The io hop: a connected TCP pair on 127.0.0.1 inside the process (ephemeral port; the listener is closed once the pair is
    /// connected).
    /// </summary>
    private sealed class Loopback : IDisposable
    {
        private readonly Socket _sender;
        private readonly Socket _receiver;
        private readonly Hop _hop;
        private readonly byte[] _buffer = new byte[16];
        private int _open = 1;
        private int _disposed;

        private Loopback(Socket sender, Socket receiver, Hop hop)
        {
            _sender = sender;
            _receiver = receiver;
            _hop = hop;
            Interlocked.Increment(ref _loopbacksOpen);
        }

        public bool IsOpen => Volatile.Read(ref _open) != 0;

        public Task Receiving { get; private set; } = Task.CompletedTask;

        private static ReadOnlySpan<byte> One => [1];

        /// <summary>The connected pair with its receive loop running, or null with the reason.</summary>
        public static Loopback? Connect(Hop hop, out string? failure)
        {
            Socket? sender = null;
            Socket? receiver = null;
            try
            {
                using (var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    listener.Listen(1);
                    sender = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    sender.Connect(listener.LocalEndPoint!);
                    receiver = listener.Accept();
                }
                if (!Equals(receiver.RemoteEndPoint, sender.LocalEndPoint))
                    throw new InvalidDataException("the loopback listener accepted another connection");
                receiver.NoDelay = true;
                var pair = new Loopback(sender, receiver, hop);
                pair.Receiving = pair.ReceiveLoop();
                failure = null;
                return pair;
            }
            catch (Exception exception) when (exception is SocketException or InvalidDataException or ObjectDisposedException)
            {
                sender?.Dispose();
                receiver?.Dispose();
                failure = exception.GetType().Name + ": " + exception.Message;
                return null;
            }
        }

        /// <summary>One byte from the probe thread; false when the pair is closed or broken.</summary>
        public bool Send()
        {
            if (!IsOpen)
                return false;
            try
            {
                return _sender.Send(One, SocketFlags.None) == 1;
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            Volatile.Write(ref _open, 0);
            _sender.Dispose();
            _receiver.Dispose();
            Interlocked.Decrement(ref _loopbacksOpen);
        }

        private async Task ReceiveLoop()
        {
            try
            {
                var read = _receiver.ReceiveAsync(_buffer.AsMemory(), SocketFlags.None);
                while (true)
                {
                    var received = await read.ConfigureAwait(false);
                    var started = Stopwatch.GetTimestamp();
                    if (received <= 0)
                        return;
                    // The next receive is posted before the hop is free again, so the next byte always finds it pending.
                    read = _receiver.ReceiveAsync(_buffer.AsMemory(), SocketFlags.None);
                    _hop.Started(started);
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // Closed by Dispose or broken; the probe thread drops the pair at its next tick.
            }
            finally
            {
                Volatile.Write(ref _open, 0);
            }
        }
    }

    /// <summary>The process counters at one moment; a window line is the difference of two.</summary>
    private readonly record struct Snapshot(
        long At, int PoolThreads, long PoolPending, long PoolCompleted, long LockContention, int Gen0, int Gen1, int Gen2,
        TimeSpan GcPause, long Allocated, TimeSpan Cpu, long LogDropped)
    {
        public static Snapshot Take(long at) => new(
            at, ThreadPool.ThreadCount, ThreadPool.PendingWorkItemCount, ThreadPool.CompletedWorkItemCount, Monitor.LockContentionCount,
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(),
            GC.GetTotalAllocatedBytes(precise: false), Environment.CpuUsage.TotalTime, QueuedConsoleSink.Dropped);
    }

    /// <summary>What the listener saw in one window.</summary>
    private readonly record struct WindowEvents(long PauseMax, long Suspensions, long GoalRaises, long Starvation, long GoalMax, long Received);

    /// <summary>The runtime's own events (NativeRuntimeEventSource), delivered on the runtime's dispatch thread.</summary>
    private sealed class RuntimeEvents : EventListener
    {
        private const string RuntimeSource = "Microsoft-Windows-DotNETRuntime";
        private const EventKeywords GcKeyword = (EventKeywords)0x1;
        private const EventKeywords ThreadingKeyword = (EventKeywords)0x10000;
        private const int GcRestartEeEnd = 3;
        private const int GcSuspendEeBegin = 9;
        private const int WorkerAdjustment = 55;
        private const uint StarvationReason = 6; // ThreadAdjustmentReasonMap: Starvation

        private long _suspendedAt;
        private long _lastGoal = -1;
        private long _pauseMax;
        private long _suspensions;
        private long _goalRaises;
        private long _starvation;
        private long _goalMax;
        private long _delivered;
        private long _windowReceived;
        private int _disposed;

        public RuntimeEvents()
        {
            Interlocked.Increment(ref _listenersCreated);
            Interlocked.Increment(ref _listenersAlive);
        }

        /// <summary>Every call of <see cref="OnEventWritten"/>, counted before anything else (also after Dispose).</summary>
        public long Delivered => Interlocked.Read(ref _delivered);

        public WindowEvents TakeWindow() => new(
            Interlocked.Exchange(ref _pauseMax, 0), Interlocked.Exchange(ref _suspensions, 0), Interlocked.Exchange(ref _goalRaises, 0),
            Interlocked.Exchange(ref _starvation, 0), Interlocked.Exchange(ref _goalMax, 0), Interlocked.Exchange(ref _windowReceived, 0));

        public override void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            base.Dispose();
            Interlocked.Decrement(ref _listenersAlive);
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            // Called from the base constructor for the sources that already exist; uses constants only.
            if (eventSource.Name == RuntimeSource)
                EnableEvents(eventSource, EventLevel.Informational, GcKeyword | ThreadingKeyword);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            Interlocked.Increment(ref _delivered);
            if (Volatile.Read(ref _disposed) != 0)
                return;
            Interlocked.Increment(ref _windowReceived);
            switch (eventData.EventId)
            {
                case GcSuspendEeBegin:
                    _suspendedAt = eventData.TimeStamp.Ticks;
                    Interlocked.Increment(ref _suspensions);
                    break;
                case GcRestartEeEnd when _suspendedAt != 0:
                    Max(ref _pauseMax, eventData.TimeStamp.Ticks - _suspendedAt);
                    _suspendedAt = 0;
                    break;
                case WorkerAdjustment when eventData.Payload is { Count: > 2 } payload && payload[1] is uint goal && payload[2] is uint reason:
                    if (_lastGoal >= 0 && goal > _lastGoal)
                        Interlocked.Increment(ref _goalRaises);
                    if (reason == StarvationReason)
                        Interlocked.Increment(ref _starvation);
                    _lastGoal = goal;
                    Max(ref _goalMax, goal);
                    break;
            }
        }

        private static void Max(ref long field, long value)
        {
            for (var seen = Interlocked.Read(ref field); value > seen; seen = Interlocked.Read(ref field))
                if (Interlocked.CompareExchange(ref field, value, seen) == seen)
                    return;
        }
    }
}
