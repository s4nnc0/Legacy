using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static class ChatRateLimiter
{
    /// <summary>The town chat requests the limiter counts apart (0501 say, 0504 shout, 0506 tell).</summary>
    public enum ChatKind { Say, Shout, Tell }

    /// <summary>Connection buckets each table holds at most; a full bucket is idle, so a full table sweeps the full ones.</summary>
    public const int TableLimit = 8192;

    /// <summary>At most one dropped line per kind in this window; the rest are counted and named on the next line.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(10);

    private static readonly object Gate = new();
    private static readonly Dictionary<(long Connection, ChatKind Kind), Bucket> ByConnection = new();
    private static readonly Dictionary<int, Bucket> ByScene = new();
    private static readonly FaultLineBudget SayLines = new(1, LinePeriod);
    private static readonly FaultLineBudget ShoutLines = new(1, LinePeriod);
    private static readonly FaultLineBudget TellLines = new(1, LinePeriod);
    private static readonly FaultLineBudget SceneLines = new(1, LinePeriod);
    private static volatile ChatRatesTestingRule _rule = ChatRatesTestingRule.Off;
    private static volatile ChatRateOptions _values = new();
    private static long _lastSweep = long.MinValue / 2;
    private static long _droppedSay;
    private static long _droppedShout;
    private static long _droppedTell;
    private static long _droppedScene;

    public static ChatRatesTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets PerConnection).</summary>
    public static ChatRateOptions Values => _values;

    /// <summary>The first test of the hook in <see cref="TownChat"/>: false under Off.</summary>
    public static bool Active => _rule == ChatRatesTestingRule.PerConnection;

    internal static Func<long> Clock { get; private set; } = static () => Environment.TickCount64;

    /// <summary>
    /// The rule and numbers of every request checked afterwards; a number outside the enum, and under PerConnection a burst or rate below
    /// 1, is refused.
    /// </summary>
    public static void Use(ChatRatesTestingRule rule, ChatRateOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.chatRates must be off or perConnection; the configuration gives {rule:D}.");
        values ??= new ChatRateOptions();
        if (rule == ChatRatesTestingRule.PerConnection && Minimum(values) < 1)
            throw new InvalidDataException("testing.chatRateValues needs every burst and rate of 1 or more; the configuration gives " +
                $"say {values.SayBurst}/{values.SayPerMinute}, shout {values.ShoutBurst}/{values.ShoutPerMinute}, " +
                $"tell {values.TellBurst}/{values.TellPerMinute}, scene shout {values.SceneShoutBurst}/{values.SceneShoutPerMinute}.");
        lock (Gate)
        {
            _values = values;
            _rule = rule;
            ByConnection.Clear();
            ByScene.Clear();
        }
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var v = _values;
        return $"Chat rates: {rule} (" + (rule == ChatRatesTestingRule.PerConnection
            ? $"a token bucket per connection: say {v.SayBurst} at once and {v.SayPerMinute} a minute, shout {v.ShoutBurst} and " +
              $"{v.ShoutPerMinute}, tell {v.TellBurst} and {v.TellPerMinute}; a shout also a token of its Generic scene " +
              $"({v.SceneShoutBurst} at once, {v.SceneShoutPerMinute} a minute); a shout with a place of the town-wide shout takes " +
              "neither; a request over a bucket is dropped unanswered (relayed to no one, the speaker answered nothing, the " +
              $"connection stays) and counted, one line per {LinePeriod.TotalSeconds:0} s per kind at most without the chat text"
            : "no limit: every say, shout and tell a connection sends reaches its handler") + ").";
    }

    /// <summary>The warning of a configuration under which no line reaches the buckets; null when they count.</summary>
    public static string? Warning() => Active && !TownChat.Retail
        ? $"Chat rates: {_rule} has no effect: testing.townChat is {TownChat.Rule}, whose say does not pass the buckets."
        : null;

    /// <summary>
    /// Whether this say/shout/tell is over a limit and must be dropped (relayed to no one, the speaker answered nothing).
    /// </summary>
    public static bool Dropped(long connectionId, ChatKind kind, int sceneKey = 0)
    {
        if (_rule != ChatRatesTestingRule.PerConnection)
            return false;
        var values = _values;
        var now = Clock();
        bool overConnection;
        var overScene = false;
        lock (Gate)
        {
            if (ByConnection.Count >= TableLimit && now - _lastSweep >= (long)LinePeriod.TotalMilliseconds)
                Sweep(now, values);
            var burst = BurstOf(kind, values);
            var perMinute = PerMinuteOf(kind, values);
            overConnection = !Find(ByConnection, (connectionId, kind), burst, now).TryTake(now, burst, perMinute);
            if (!overConnection && sceneKey != 0 && kind == ChatKind.Shout)
                overScene = !Find(ByScene, sceneKey, values.SceneShoutBurst, now)
                    .TryTake(now, values.SceneShoutBurst, values.SceneShoutPerMinute);
        }
        if (!overConnection && !overScene)
            return false;
        Count(kind, overConnection, connectionId, sceneKey, values);
        return true;
    }

    private static void Count(ChatKind kind, bool overConnection, long connectionId, int sceneKey, ChatRateOptions values)
    {
        string? line;
        if (!overConnection && kind == ChatKind.Shout)
        {
            var dropped = Interlocked.Increment(ref _droppedScene);
            line = SceneLines.Admit($"Game[{connectionId}] shout dropped: scene 0x{sceneKey:X8} is over its " +
                $"shout cap ({values.SceneShoutBurst} at once, {values.SceneShoutPerMinute} a minute); {dropped} scene shouts dropped " +
                "since the start (chatRates)");
        }
        else
        {
            line = kind switch
            {
                ChatKind.Say => SayLines.Admit($"Game[{connectionId}] say dropped: over its connection's rate " +
                    $"({values.SayBurst} at once, {values.SayPerMinute} a minute); {Interlocked.Increment(ref _droppedSay)} says dropped " +
                    "since the start (chatRates)"),
                ChatKind.Shout => ShoutLines.Admit($"Game[{connectionId}] shout dropped: over its connection's rate " +
                    $"({values.ShoutBurst} at once, {values.ShoutPerMinute} a minute); {Interlocked.Increment(ref _droppedShout)} shouts " +
                    "dropped since the start (chatRates)"),
                _ => TellLines.Admit($"Game[{connectionId}] tell dropped: over its connection's rate " +
                    $"({values.TellBurst} at once, {values.TellPerMinute} a minute); {Interlocked.Increment(ref _droppedTell)} tells dropped " +
                    "since the start (chatRates)"),
            };
        }
        if (line is not null)
            ConsoleLog.Warning(line);
    }

    private static int BurstOf(ChatKind kind, ChatRateOptions v) => kind switch
    {
        ChatKind.Say => v.SayBurst,
        ChatKind.Shout => v.ShoutBurst,
        _ => v.TellBurst,
    };

    private static int PerMinuteOf(ChatKind kind, ChatRateOptions v) => kind switch
    {
        ChatKind.Say => v.SayPerMinute,
        ChatKind.Shout => v.ShoutPerMinute,
        _ => v.TellPerMinute,
    };

    private static int Minimum(ChatRateOptions v) =>
        Math.Min(Math.Min(Math.Min(v.SayBurst, v.SayPerMinute), Math.Min(v.ShoutBurst, v.ShoutPerMinute)),
            Math.Min(Math.Min(v.TellBurst, v.TellPerMinute), Math.Min(v.SceneShoutBurst, v.SceneShoutPerMinute)));

    private static Bucket Find<TKey>(Dictionary<TKey, Bucket> table, TKey key, int burst, long now) where TKey : notnull
    {
        if (table.TryGetValue(key, out var bucket))
            return bucket;
        bucket = new Bucket(burst, now);
        table[key] = bucket;
        return bucket;
    }

    private static void Sweep(long now, ChatRateOptions values)
    {
        _lastSweep = now;
        foreach (var (key, bucket) in ByConnection.ToArray())
            if (bucket.WouldBeFull(now, BurstOf(key.Kind, values), PerMinuteOf(key.Kind, values)))
                ByConnection.Remove(key);
    }

    /// <summary>A token bucket in milliseconds; read and changed under <see cref="Gate"/> only (the same shape as the login one).</summary>
    private sealed class Bucket(int burst, long now)
    {
        private double _tokens = burst;
        private long _stamp = now;

        public bool TryTake(long now, int burst, int perMinute)
        {
            Refill(now, burst, perMinute);
            if (_tokens < 1)
                return false;
            _tokens -= 1;
            return true;
        }

        public bool WouldBeFull(long now, int burst, int perMinute) =>
            _tokens + Math.Max(0, now - _stamp) * (perMinute / 60_000.0) >= burst;

        private void Refill(long now, int burst, int perMinute)
        {
            if (now > _stamp)
            {
                _tokens = Math.Min(burst, _tokens + (now - _stamp) * (perMinute / 60_000.0));
                _stamp = now;
            }
            else if (_tokens > burst)
            {
                _tokens = burst;
            }
        }
    }
}
