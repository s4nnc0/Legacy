using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

public static class LockProbe
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(10);

    /// <summary>The probed places, in the order of the line's fields.</summary>
    public enum Site
    {
        /// <summary>ScenePresence's lock, taken by the push queue's last look at a body push (scene entry reconcile).</summary>
        Scene,

        /// <summary>
        /// ScenePresence's lock, taken by the Arena room prune for each member (under the room lock, or outside it under roomPages
        /// indexed).
        /// </summary>
        RoomScene,

        /// <summary>ArenaRoomRegistry's lock, every acquisition in its partial files (departures, pages, preparation, pushes).</summary>
        Rooms,

        /// <summary>The view lock of one connection under scene entry reconcile (PeerInterest).</summary>
        View,

        /// <summary>A request waiting for another request's storage read of the same character (read model).</summary>
        Flight,

        /// <summary>The storage read of a character on a request path (read model miss).</summary>
        Read,
    }

    /// <summary>Counts of the character read model, process-wide.</summary>
    public enum Tally
    {
        RecordHits,
        RecordMisses,
        RecordStale,
        RecordWarms,
        RecordWarmDrops,
        RecordWarmFailures,
    }

    private static readonly string[] SiteNames = ["scene", "roomScene", "rooms", "view", "flight", "read"];
    private static readonly string[] TallyNames = ["recordHits", "recordMisses", "recordStale", "recordWarms", "recordWarmDrops", "recordWarmFailures"];
    private const int BucketCount = 256;

    /// <summary>The fields of a window line, in their order.</summary>
    public static readonly IReadOnlyList<string> WindowKeys = BuildKeys();

    private sealed class Counters
    {
        public long Attempts;
        public long Waited;
        public long WaitTicks;
        public long MaxTicks;
        public readonly long[] Buckets = new long[BucketCount];
    }

    private static readonly Counters[] Sites = [new(), new(), new(), new(), new(), new()];
    private static readonly long[] Tallies = new long[TallyNames.Length];
    private static readonly object StartGate = new();
    private static readonly object? SceneGateObject = PlainLock(typeof(Game.ScenePresence), "Gate");
    private static readonly object? ConsoleGateObject = PlainLock(typeof(ConsoleLog), "Sync");
    private static volatile bool _active;
    private static Sampler? _sampler;
    private static long _faults;

    /// <summary>The rule the server runs with (testing.lockProbe).</summary>
    public static LockProbeTestingRule Rule { get; private set; } = LockProbeTestingRule.Off;

    /// <summary>True under Log.</summary>
    public static bool Active => _active;

    /// <summary>Whether reflection found the scene presence lock and the console lock (plain objects).</summary>
    public static bool SceneGateFound => SceneGateObject is not null;

    public static bool ConsoleGateFound => ConsoleGateObject is not null;

    /// <summary>Probe threads ever started in this process.</summary>
    internal static int SamplersStarted;

    /// <summary>Whether a probe thread runs now.</summary>
    internal static bool SamplerAlive => Volatile.Read(ref _sampler)?.Alive ?? false;

    /// <summary>The scene presence lock for a probed call from outside ScenePresence; null under Off or when not found.</summary>
    internal static object? SceneGate => _active ? SceneGateObject : null;

    public static void Use(LockProbeTestingRule rule) => Use(rule, DefaultWindow, null);

    /// <summary>Log starts the probe thread (a second Log keeps it); Off stops it.</summary>
    internal static void Use(LockProbeTestingRule rule, TimeSpan window, Action<string>? sink)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.lockProbe has an unknown value ({(int)rule}).");
        if (window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window));
        Sampler? stopped = null;
        lock (StartGate)
        {
            if (rule == LockProbeTestingRule.Log)
            {
                if (_sampler is null)
                {
                    Clear();
                    var sampler = new Sampler(window, sink ?? ConsoleLog.Info);
                    _sampler = sampler;
                    _active = true;
                    Interlocked.Increment(ref SamplersStarted);
                    sampler.Start();
                }
            }
            else
            {
                _active = false;
                stopped = _sampler;
                _sampler = null;
            }
            Rule = rule;
        }
        // Joined outside the start gate.
        stopped?.Stop();
    }

    /// <summary>
    /// Takes <paramref name="gate"/> as <c>lock</c> does; under Log a refused non-waiting try is counted and the wait timed.
    /// </summary>
    public static Held Hold(object gate, Site site)
    {
        if (!_active)
            Monitor.Enter(gate);
        else
            Enter(gate, site);
        return new Held(gate);
    }

    /// <summary>The start of a timed wait: the clock under Log, 0 under Off (then <see cref="Timed"/> counts nothing).</summary>
    internal static long Stamp() => _active ? Stopwatch.GetTimestamp() : 0;

    /// <summary>
    /// The time a thread spent waiting at a site outside a monitor (a flight wait, a storage read) since <see cref="Stamp"/>.
    /// </summary>
    internal static void Timed(Site site, long startTimestamp)
    {
        if (startTimestamp == 0 || !_active)
            return;
        var counters = Sites[(int)site];
        Interlocked.Increment(ref counters.Attempts);
        Record(counters, Stopwatch.GetTimestamp() - startTimestamp);
    }

    internal static void Count(Tally tally)
    {
        if (_active)
            Interlocked.Increment(ref Tallies[(int)tally]);
    }

    /// <summary>The attempts of a site in the window so far.</summary>
    internal static long Attempts(Site site) => Interlocked.Read(ref Sites[(int)site].Attempts);

    /// <summary>The timed waits of a site in the window so far.</summary>
    internal static long Waited(Site site) => Interlocked.Read(ref Sites[(int)site].Waited);

    /// <summary>The start line's description of what is probed.</summary>
    public static string Describe() =>
        "every 10 s one \"Lock probe 10s:\" line: for the scene presence lock taken from outside ScenePresence, the Arena room lock " +
        "(every acquisition), the scene entry view lock, the read model's flight waits and its storage reads the attempts, the waits and their " +
        "p50/p99/max; the share of non-waiting tries refused on the scene presence lock (its record answers included; " + (SceneGateFound ? "found" : "not found") +
        ") and on the console lock (" + (ConsoleGateFound ? "found" : "not found") + "); the read model's hits, misses, stale reads and warm reads";

    private static void Enter(object gate, Site site)
    {
        var counters = Sites[(int)site];
        Interlocked.Increment(ref counters.Attempts);
        if (Monitor.TryEnter(gate))
            return;
        var start = Stopwatch.GetTimestamp();
        Monitor.Enter(gate);
        Record(counters, Stopwatch.GetTimestamp() - start);
    }

    private static void Record(Counters counters, long ticks)
    {
        if (ticks < 0)
            ticks = 0;
        Interlocked.Increment(ref counters.Waited);
        Interlocked.Add(ref counters.WaitTicks, ticks);
        Interlocked.Increment(ref counters.Buckets[Bucket(ticks)]);
        var max = Volatile.Read(ref counters.MaxTicks);
        while (ticks > max)
        {
            var seen = Interlocked.CompareExchange(ref counters.MaxTicks, ticks, max);
            if (seen == max)
                break;
            max = seen;
        }
    }

    /// <summary>Four buckets per power of two; values below 8 have a bucket each.</summary>
    internal static int Bucket(long ticks)
    {
        if (ticks < 8)
            return (int)Math.Max(ticks, 0);
        var octave = 63 - BitOperations.LeadingZeroCount((ulong)ticks);
        var shift = octave - 2;
        var sub = (int)((ticks >> shift) & 3);
        return Math.Min(8 + (octave - 3) * 4 + sub, BucketCount - 1);
    }

    /// <summary>The largest value of a bucket.</summary>
    internal static long Upper(int bucket)
    {
        if (bucket < 8)
            return bucket;
        var octave = (bucket - 8) / 4 + 3;
        var sub = (bucket - 8) % 4;
        var shift = octave - 2;
        return ((4L + sub + 1) << shift) - 1;
    }

    private static void Clear()
    {
        foreach (var counters in Sites)
        {
            Interlocked.Exchange(ref counters.Attempts, 0);
            Interlocked.Exchange(ref counters.Waited, 0);
            Interlocked.Exchange(ref counters.WaitTicks, 0);
            Interlocked.Exchange(ref counters.MaxTicks, 0);
            for (var bucket = 0; bucket < BucketCount; bucket++)
                Interlocked.Exchange(ref counters.Buckets[bucket], 0);
        }
        for (var tally = 0; tally < Tallies.Length; tally++)
            Interlocked.Exchange(ref Tallies[tally], 0);
    }

    private static object? PlainLock(Type owner, string name)
    {
        var field = owner.GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
        return field is not null && field.FieldType == typeof(object) && field.GetValue(null) is { } gate &&
               gate.GetType() == typeof(object)
            ? gate
            : null;
    }

    private static string[] BuildKeys()
    {
        var keys = new List<string> { "windowMs" };
        foreach (var site in SiteNames)
        {
            keys.Add(site + "N");
            keys.Add(site + "Waited");
            keys.Add(site + "WaitMs");
            keys.Add(site + "WaitP50Ms");
            keys.Add(site + "WaitP99Ms");
            keys.Add(site + "WaitMaxMs");
        }
        keys.Add("sceneHeldPct");
        keys.Add("logHeldPct");
        keys.Add("heldSamples");
        keys.AddRange(TallyNames);
        keys.Add("probeFaults");
        return [.. keys];
    }

    /// <summary>One lock held by <see cref="Hold"/>; Dispose releases it.</summary>
    public readonly struct Held : IDisposable
    {
        private readonly object _gate;

        internal Held(object gate) => _gate = gate;

        public void Dispose() => Monitor.Exit(_gate);
    }

    /// <summary>The probe thread: the held-share tries and one line per window.</summary>
    private sealed class Sampler
    {
        private readonly long _windowTicks;
        private readonly string _prefix;
        private readonly Action<string> _sink;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _stop = new(false, 0);
        private readonly StringBuilder _line = new(1536);
        private readonly long[] _buckets = new long[BucketCount];
        private long _sceneBusy, _logBusy, _samples;
        private long _lastFaultReport;

        public Sampler(TimeSpan window, Action<string> sink)
        {
            _windowTicks = (long)(window.TotalSeconds * Stopwatch.Frequency);
            _prefix = "Lock probe " + window.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "s: ";
            _sink = sink;
            _thread = new Thread(Run) { IsBackground = true, Name = "Lock probe" };
        }

        public bool Alive => _thread.IsAlive;

        public void Start() => _thread.Start();

        public void Stop()
        {
            _stop.Set();
            if (_thread.IsAlive && Thread.CurrentThread != _thread)
                _thread.Join(TimeSpan.FromSeconds(2));
        }

        private void Run()
        {
            var windowStart = Stopwatch.GetTimestamp();
            while (!_stop.Wait(1))
            {
                try
                {
                    _samples++;
                    if (SceneGateObject is { } scene)
                    {
                        if (Monitor.TryEnter(scene))
                            Monitor.Exit(scene);
                        else
                            _sceneBusy++;
                    }
                    if (ConsoleGateObject is { } console)
                    {
                        if (Monitor.TryEnter(console))
                            Monitor.Exit(console);
                        else
                            _logBusy++;
                    }
                    var now = Stopwatch.GetTimestamp();
                    if (now - windowStart < _windowTicks)
                        continue;
                    // The next window starts before this one is built: a window that throws is not tried again every millisecond.
                    var elapsed = now - windowStart;
                    windowStart = now;
                    _sink(Window(elapsed));
                }
                catch (Exception exception)
                {
                    var faults = Interlocked.Increment(ref _faults);
                    var now = Stopwatch.GetTimestamp();
                    if (now - _lastFaultReport >= _windowTicks)
                    {
                        _lastFaultReport = now;
                        try
                        {
                            ConsoleLog.Warning($"Lock probe: a window failed ({faults} so far): {exception.GetType().Name}: {exception.Message}");
                        }
                        catch (Exception)
                        {
                            // The console itself failed; the fault is counted in probeFaults.
                        }
                    }
                }
            }
        }

        private string Window(long elapsedTicks)
        {
            var line = _line.Clear();
            line.Append(_prefix);
            Field(line, "windowMs", Ms(elapsedTicks));
            for (var site = 0; site < Sites.Length; site++)
            {
                var counters = Sites[site];
                var attempts = Interlocked.Exchange(ref counters.Attempts, 0);
                var waited = Interlocked.Exchange(ref counters.Waited, 0);
                var waitTicks = Interlocked.Exchange(ref counters.WaitTicks, 0);
                var maxTicks = Interlocked.Exchange(ref counters.MaxTicks, 0);
                long counted = 0;
                for (var bucket = 0; bucket < BucketCount; bucket++)
                    counted += _buckets[bucket] = Interlocked.Exchange(ref counters.Buckets[bucket], 0);
                var name = SiteNames[site];
                Field(line, name + "N", attempts);
                Field(line, name + "Waited", waited);
                Field(line, name + "WaitMs", Ms(waitTicks));
                Field(line, name + "WaitP50Ms", Ms(Math.Min(Percentile(counted, 0.50), maxTicks)));
                Field(line, name + "WaitP99Ms", Ms(Math.Min(Percentile(counted, 0.99), maxTicks)));
                Field(line, name + "WaitMaxMs", Ms(maxTicks));
            }
            var samples = _samples;
            Field(line, "sceneHeldPct", SceneGateObject is null || samples == 0 ? -1 : 100.0 * _sceneBusy / samples, "0.0");
            Field(line, "logHeldPct", ConsoleGateObject is null || samples == 0 ? -1 : 100.0 * _logBusy / samples, "0.0");
            Field(line, "heldSamples", samples);
            _samples = _sceneBusy = _logBusy = 0;
            for (var tally = 0; tally < Tallies.Length; tally++)
                Field(line, TallyNames[tally], Interlocked.Exchange(ref Tallies[tally], 0));
            Field(line, "probeFaults", Interlocked.Read(ref _faults));
            line.Length--;
            return line.ToString();
        }

        /// <summary>Nearest rank over the copied buckets: the upper edge of the bucket that holds it; 0 when empty.</summary>
        private long Percentile(long count, double fraction)
        {
            if (count == 0)
                return 0;
            var rank = Math.Max(1, (long)Math.Ceiling(fraction * count));
            long seen = 0;
            for (var bucket = 0; bucket < BucketCount; bucket++)
            {
                seen += _buckets[bucket];
                if (seen >= rank)
                    return Upper(bucket);
            }
            return Upper(BucketCount - 1);
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static void Field(StringBuilder line, string key, long value) =>
            line.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append(' ');

        private static void Field(StringBuilder line, string key, double value, string format = "0.000") =>
            line.Append(key).Append('=').Append(value.ToString(format, CultureInfo.InvariantCulture)).Append(' ');
    }
}
