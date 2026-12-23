using System.Net;
using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

public static class ConnectionRateLimiter
{
    /// <summary>The addresses kept at most.</summary>
    public const int Capacity = 65_536;

    /// <summary>
    /// At most one WARN line in this period for the whole process (every port together); the others are counted on the next line.
    /// </summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>How often the refusals of the period are written as one line and idle buckets are pruned.</summary>
    public static readonly TimeSpan SummaryPeriod = TimeSpan.FromSeconds(60);

    /// <summary>A bucket not touched for this long (so refilled to full) is pruned.</summary>
    public static readonly TimeSpan IdleKept = TimeSpan.FromMinutes(5);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<AddressKey, Bucket> Buckets = new();
    private static readonly object TimerGate = new();
    private static readonly object LineLock = new();
    private static volatile ConnectionRatesTestingRule _rule = ConnectionRatesTestingRule.Off;
    private static volatile ConnectionRateOptions _values = new();
    private static ITimer? _summaryTimer;
    private static long _lastLine = long.MinValue / 2;
    private static long _hiddenLines;
    private static long _refused;
    private static long _allowed;
    private static long _notKept;
    private static long _unreadable;
    private static long _resetFailures;
    private static long _windowRefused;
    private static long _summaryFailures;

    public static ConnectionRatesTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets PerAddress).</summary>
    public static ConnectionRateOptions Values => _values;

    /// <summary>The first test of the hook in the accept loops: false under Off.</summary>
    public static bool Active => _rule == ConnectionRatesTestingRule.PerAddress;

    /// <summary>Connections reset over the rate since the start.</summary>
    public static long Refused => Interlocked.Read(ref _refused);

    /// <summary>Connections given a token since the start.</summary>
    public static long Allowed => Interlocked.Read(ref _allowed);

    /// <summary>Connections whose peer address could not be read (counted under <see cref="AddressKey.Unknown"/>).</summary>
    public static long Unreadable => Interlocked.Read(ref _unreadable);

    /// <summary>The addresses with a bucket now.</summary>
    internal static int Count => Buckets.Count;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action<Socket> Reset { get; set; } = static socket => socket.Close(0);

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>
    /// The rule and numbers of every connection accepted afterwards; a number outside the enum, and under PerAddress a rate or burst below
    /// 1, is refused.
    /// </summary>
    public static void Use(ConnectionRatesTestingRule rule, ConnectionRateOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.connectionRates must be off or perAddress; the configuration gives {rule:D}.");
        values ??= new ConnectionRateOptions();
        if (rule == ConnectionRatesTestingRule.PerAddress && (values.Rate < 1 || values.Burst < 1))
            throw new InvalidDataException("testing.connectionRateValues needs rate and burst of 1 or more; the configuration gives " +
                $"rate {values.Rate}, burst {values.Burst}.");
        lock (TimerGate)
        {
            _values = values;
            _rule = rule;
            if (rule == ConnectionRatesTestingRule.PerAddress)
                _summaryTimer ??= Timers.CreateTimer(static _ => SweepFromTimer(), null, SummaryPeriod, SummaryPeriod);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
                Buckets.Clear();
            }
        }
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        return $"Connection rates: {rule} (" + (rule == ConnectionRatesTestingRule.PerAddress
            ? $"a token bucket per source address (an IPv6 address by its /64): at most {values.Burst} new connections at once and " +
              $"{values.Rate} a second after, one over it reset before its line, key agreement and hello, the others go on; one line " +
              $"a second at most over every port, a summary every {SummaryPeriod.TotalSeconds:0} s"
            : "no rate: every accepted connection gets its line, key agreement and hello") + ").";
    }

    /// <summary>In the accept loop, before the connection is handed on.</summary>
    internal static bool Closes(TcpListener listener, TcpClient client)
    {
        if (!Active)
            return false;
        IPAddress? remote = null;
        try
        {
            remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        var key = AddressKey.Of(remote);
        if (key == AddressKey.Unknown)
            Interlocked.Increment(ref _unreadable);
        if (Allow(key))
        {
            Interlocked.Increment(ref _allowed);
            return false;
        }
        var refused = Interlocked.Increment(ref _refused);
        Interlocked.Increment(ref _windowRefused);
        try
        {
            // An abortive close: the peer gets a reset and the server keeps no TIME_WAIT.
            Reset(client.Client);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            Interlocked.Increment(ref _resetFailures);
        }
        try
        {
            client.Dispose();
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        var port = listener.LocalEndpoint is IPEndPoint local ? local.Port : 0;
        if (TryLine(out var hidden))
            LastChance.GuardedLine(error: false, $"Connection rates: {key} over {_values.Rate}/s (burst {_values.Burst}) on port {port}; " +
                "closed before the key agreement" + (hidden > 0 ? $" ({hidden} more not shown)" : "") +
                $" (connectionRates; {refused} refused since the start).");
        return true;
    }

    internal static bool Allow(AddressKey address)
    {
        var values = _values;
        var now = Clock();
        if (!Buckets.TryGetValue(address, out var bucket))
        {
            if (Buckets.Count >= Capacity)
            {
                Prune(now, values);
                if (Buckets.Count >= Capacity)
                {
                    Interlocked.Increment(ref _notKept);
                    return true;
                }
            }
            bucket = Buckets.GetOrAdd(address, (_, start) => new Bucket(start.Burst, start.Now), (Burst: values.Burst, Now: now));
        }
        return bucket.TryTake(now, values);
    }

    private static bool TryLine(out long hidden)
    {
        var at = Clock();
        lock (LineLock)
        {
            if (at - _lastLine < (long)LinePeriod.TotalMilliseconds)
            {
                _hiddenLines++;
                hidden = 0;
                return false;
            }
            _lastLine = at;
            hidden = _hiddenLines;
            _hiddenLines = 0;
            return true;
        }
    }

    /// <summary>The refusals of the period as one line when there are any, and idle buckets dropped (the timer's work).</summary>
    internal static void Sweep()
    {
        var now = Clock();
        Prune(now, _values);
        var refused = Interlocked.Exchange(ref _windowRefused, 0);
        if (refused == 0)
            return;
        LastChance.GuardedLine(error: false, $"Connection rates: {refused} connections refused in the last {SummaryPeriod.TotalSeconds:0} s; " +
            $"{Refused} since the start; {Count} addresses tracked (connectionRates).");
    }

    private static void Prune(long now, ConnectionRateOptions values)
    {
        var idle = (long)IdleKept.TotalMilliseconds;
        foreach (var pair in Buckets)
            if (pair.Value.IdleFor(now) >= idle)
                ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<AddressKey, Bucket>>)Buckets).Remove(pair);
    }

    private static void SweepFromTimer()
    {
        try
        {
            Sweep();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _summaryFailures);
            LastChance.GuardedLine(error: false, $"Connection rates sweep failed: {exception.GetType().Name}: {exception.Message}.");
        }
    }

    private sealed class Bucket(int burst, long tick)
    {
        private readonly object _gate = new();
        private double _tokens = burst;
        private long _tick = tick;

        /// <summary>Refills by the time since the last call and takes one token when there is one.</summary>
        public bool TryTake(long now, ConnectionRateOptions values)
        {
            lock (_gate)
            {
                var elapsed = now - _tick;
                if (elapsed > 0)
                {
                    _tokens = Math.Min(values.Burst, _tokens + elapsed / 1000.0 * values.Rate);
                    _tick = now;
                }
                if (_tokens >= 1)
                {
                    _tokens -= 1;
                    return true;
                }
                return false;
            }
        }

        /// <summary>Milliseconds since the last take (a full, untouched bucket is pruned).</summary>
        public long IdleFor(long now)
        {
            lock (_gate)
                return now - _tick;
        }
    }
}
