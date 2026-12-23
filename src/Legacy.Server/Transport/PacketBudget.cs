using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Login;

namespace Legacy.Server.Transport;

public static class PacketBudget
{
    /// <summary>Game packets a second.</summary>
    public const int GameRate = 100;

    /// <summary>
    /// Game packets a connection may send at once: the hydration of 64 bodies is 192 requests; the burst holds every one of them asked five
    /// times over.
    /// </summary>
    public const int GameBurst = 1000;

    /// <summary>
    /// Battle packets a second: a seat sends a class-0x65 report every 12 frames and at every motion change, about 9 a second.
    /// </summary>
    public const int BattleRate = 60;

    /// <summary>Battle packets a connection may send at once (a window in the background sends in lumps).</summary>
    public const int BattleBurst = 600;

    /// <summary>Login requests a second: the login, server and character screens send a handful, one per click.</summary>
    public const int LoginRate = 5;

    /// <summary>Login requests a connection may send at once.</summary>
    public const int LoginBurst = 20;

    /// <summary>The reserve's rate, Game and Battle alike.</summary>
    public const int ReserveRate = 2;

    /// <summary>The reserve's burst: such packets a connection may send at once.</summary>
    public const int ReserveBurst = 60;

    /// <summary>A packet weighs one token more for every this many bytes of its length (the client's own are far below it).</summary>
    public const int WeightBytes = 4096;

    /// <summary>The window of the hard limit.</summary>
    public static readonly TimeSpan HardWindow = TimeSpan.FromSeconds(10);

    /// <summary>A connection that sends more than this many times its rate within <see cref="HardWindow"/> is closed.</summary>
    public const int HardFactor = 10;

    /// <summary>The summary line's period.</summary>
    public static readonly TimeSpan SummaryPeriod = TimeSpan.FromSeconds(60);

    /// <summary>One connection's drop line, at most this often.</summary>
    public static readonly TimeSpan WarnInterval = TimeSpan.FromSeconds(10);

    /// <summary>Drop lines a second over all connections; the rest are counted in the summary.</summary>
    internal const int GlobalLinesPerSecond = 20;

    /// <summary>One packet in thousandths of a token; a bucket refills <c>rate</c> thousandths a millisecond.</summary>
    private const long Token = 1000;

    private static readonly long HardWindowMilliseconds = (long)HardWindow.TotalMilliseconds;
    private static readonly long WarnMilliseconds = (long)WarnInterval.TotalMilliseconds;
    private static readonly ConditionalWeakTable<object, Bucket> Buckets = new();
    private static readonly object TimerGate = new();
    private static readonly object LineGate = new();
    private static readonly string[] Names = ["Game", "Battle", "Login"];
    private static readonly long[] SummaryDropped = new long[3];
    private static readonly long[] SummaryConnections = new long[3];
    private static readonly long[] SummaryHardCloses = new long[3];
    private static readonly long[] SummaryEmptyCloses = new long[3];

    private static volatile bool _active;
    private static PacketBudgetTestingRule _rule = PacketBudgetTestingRule.None;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static int _epoch;
    private static long _summarySuppressed;
    private static long _summaryFailures;
    private static long _globalSecond = long.MinValue;
    private static int _globalLines;
    private static long _dropped;
    private static long _closed;

    private enum Service
    {
        Game,
        Battle,
        Login,
    }

    /// <summary>What a packet that finds its bucket empty does.</summary>
    private enum Kind
    {
        /// <summary>Dropped unanswered (the shared bucket).</summary>
        Droppable,

        /// <summary>Drawn on the reserve; past it the connection closes.</summary>
        Reserve,

        /// <summary>Drawn on the shared bucket; past it the connection closes (before the Game login, Login).</summary>
        Closes,
    }

    private enum Verdict
    {
        Pass,
        Drop,
        CloseEmpty,
        CloseHard,
    }

    public static PacketBudgetTestingRule Rule => _rule;

    /// <summary>The first test of every hook: false under none.</summary>
    public static bool Active => _active;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>Packets dropped since the start (every service).</summary>
    internal static long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Connections closed by the budget since the start (every service).</summary>
    internal static long Closed => Interlocked.Read(ref _closed);

    public static void Use(PacketBudgetTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.packetBudget must be none or throttle; the configuration gives {rule:D}.");
        lock (TimerGate)
        {
            _rule = rule;
            _active = rule == PacketBudgetTestingRule.Throttle;
            if (_active)
            {
                _summaryTimer ??= Timers.CreateTimer(static _ => FlushSummaryFromTimer(), null, SummaryPeriod, SummaryPeriod);
            }
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop instead of losing up to 60 s (registered once, outside the timer's lock).
        if (rule == PacketBudgetTestingRule.Throttle && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("packet budget/min", FlushSummary);
        if (!_active)
            FlushSummary();
    }

    /// <summary>Game, before the packet's send gate: true drops the packet unanswered (the caller goes on with the next one).</summary>
    public static bool DropsGame(GameSessionContext session, byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(packet);
        var opcode = packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : -1;
        var kind = session.CharacterId <= 0 ? Kind.Closes : PacketFaults.IsSceneChange(opcode) ? Kind.Reserve : Kind.Droppable;
        return Admit(session, Service.Game, session.ConnectionId, opcode, packet.Length, kind);
    }

    /// <summary>Battle, at the top of the processor: true answers the packet with nothing.</summary>
    public static bool DropsBattle(BattleSessionContext session, ReadOnlySpan<byte> packet)
    {
        if (PacketFaults.InBattle)
            return false;
        ArgumentNullException.ThrowIfNull(session);
        var key = PacketFaults.BattleKey(packet);
        var droppable = key == PacketFaults.ReportKey || key == (int)BattleOpcode.ClientProtocolReport;
        return Admit(session, Service.Battle, session.ConnectionId, key, packet.Length, droppable ? Kind.Droppable : Kind.Reserve);
    }

    /// <summary>
    /// Login, before the request: every Login request waits on its answer, so a request that finds the bucket empty closes the connection
    /// (never true).
    /// </summary>
    public static bool DropsLogin(LoginSessionContext session, ushort opcode, int length)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Admit(session, Service.Login, session.ConnectionId, opcode, length, Kind.Closes);
    }

    private static (int Rate, int Burst) Limits(Service service) => service switch
    {
        Service.Game => (GameRate, GameBurst),
        Service.Battle => (BattleRate, BattleBurst),
        _ => (LoginRate, LoginBurst),
    };

    internal static int HardLimitOf(int rate) => checked(HardFactor * rate * (int)HardWindow.TotalSeconds);

    /// <summary>A packet's weight in tokens: one, and one more for every <see cref="WeightBytes"/> bytes.</summary>
    internal static int WeightOf(int length) => 1 + Math.Max(0, length) / WeightBytes;

    private static bool Admit(object session, Service service, long connectionId, int opcode, int length, Kind kind)
    {
        var (rate, burst) = Limits(service);
        var hard = HardLimitOf(rate);
        var weight = WeightOf(length);
        var cost = weight * Token;
        var now = Clock();
        var bucket = Buckets.GetValue(session, static _ => new Bucket());
        var epoch = Volatile.Read(ref _epoch);
        Verdict verdict;
        long estimate;
        long dropped = 0;
        int suppressed = 0;
        bool warn = false, newInWindow = false;
        lock (bucket)
        {
            if (!bucket.Started)
            {
                bucket.Started = true;
                bucket.Tokens = burst * Token;
                bucket.Reserve = ReserveBurst * Token;
                bucket.Refilled = now;
                bucket.WindowStart = now;
            }
            else if (now > bucket.Refilled)
            {
                var elapsed = now - bucket.Refilled;
                bucket.Tokens = Math.Min(burst * Token, bucket.Tokens + elapsed * rate);
                bucket.Reserve = Math.Min(ReserveBurst * Token, bucket.Reserve + elapsed * ReserveRate);
                bucket.Refilled = now;
            }
            // The hard window slides: the previous window's arrivals count for the part of it still within the last window, the current
            // one's in full.
            var into = now - bucket.WindowStart;
            if (into >= HardWindowMilliseconds)
            {
                var windows = into / HardWindowMilliseconds;
                bucket.Previous = windows == 1 ? bucket.Arrivals : 0;
                bucket.Arrivals = 0;
                bucket.WindowStart += windows * HardWindowMilliseconds;
                into -= windows * HardWindowMilliseconds;
            }
            else if (into < 0)
            {
                into = 0;
            }
            bucket.Arrivals += weight;
            estimate = (bucket.Previous * (HardWindowMilliseconds - into) + bucket.Arrivals * HardWindowMilliseconds) /
                HardWindowMilliseconds;
            if (estimate > hard)
            {
                verdict = Verdict.CloseHard;
            }
            else if (kind == Kind.Reserve)
            {
                if (bucket.Reserve >= cost)
                {
                    bucket.Reserve -= cost;
                    verdict = Verdict.Pass;
                }
                else
                {
                    verdict = Verdict.CloseEmpty;
                }
            }
            else if (bucket.Tokens >= cost)
            {
                bucket.Tokens -= cost;
                verdict = Verdict.Pass;
            }
            else if (kind == Kind.Closes)
            {
                verdict = Verdict.CloseEmpty;
            }
            else
            {
                verdict = Verdict.Drop;
                dropped = ++bucket.Dropped;
                if (bucket.Epoch != epoch)
                {
                    bucket.Epoch = epoch;
                    newInWindow = true;
                }
                warn = now - bucket.LastWarn >= WarnMilliseconds;
                if (warn)
                {
                    suppressed = bucket.Suppressed;
                    bucket.Suppressed = 0;
                    bucket.LastWarn = now;
                }
                else
                {
                    bucket.Suppressed++;
                }
            }
        }
        if (verdict == Verdict.Pass)
            return false;
        var index = (int)service;
        var name = Names[index];
        if (verdict == Verdict.Drop)
        {
            Interlocked.Increment(ref _dropped);
            Interlocked.Increment(ref SummaryDropped[index]);
            if (newInWindow)
                Interlocked.Increment(ref SummaryConnections[index]);
            if (warn && !TryGlobalLine(now))
            {
                warn = false;
                Interlocked.Increment(ref _summarySuppressed);
                // The connection's next line names these drops too (this one and those before it since its last line).
                lock (bucket)
                    bucket.Suppressed += suppressed + 1;
            }
            if (warn)
                ConsoleLog.Warning($"{name}[{connectionId}] {OpcodeText(opcode)} ({length} B) dropped unanswered: over the packet " +
                    $"budget ({rate}/s, burst {burst}); {dropped} dropped on this connection" +
                    (suppressed > 0 ? $", {suppressed} since the last line" : "") + " (packetBudget)");
            return true;
        }
        Interlocked.Increment(ref _closed);
        if (verdict == Verdict.CloseHard)
        {
            Interlocked.Increment(ref SummaryHardCloses[index]);
            throw new PacketBudgetException($"{name} packet budget: {estimate} packets within the last {HardWindow.TotalSeconds:0} s, " +
                $"over {HardFactor}x the budget of {rate}/s ({hard}); the connection closes (packetBudget).");
        }
        Interlocked.Increment(ref SummaryEmptyCloses[index]);
        if (kind == Kind.Reserve)
        {
            var reserved = service == Service.Game
                ? "a scene change is not dropped"
                : "a Battle packet other than a class-0x65 report or 7F:01 is not dropped";
            throw new PacketBudgetException($"{name} {OpcodeText(opcode)} ({length} B) over the reserve of the packets it cannot " +
                $"drop ({ReserveRate}/s, burst {ReserveBurst}): {reserved}; the connection closes (packetBudget).");
        }
        var what = service == Service.Game ? "a packet before the login is not dropped" : "a Login request is not dropped";
        throw new PacketBudgetException($"{name} {OpcodeText(opcode)} ({length} B) over the packet budget ({rate}/s, burst " +
            $"{burst}): {what}; the connection closes (packetBudget).");
    }

    private static bool TryGlobalLine(long now)
    {
        var second = now / 1000;
        lock (LineGate)
        {
            if (second != _globalSecond)
            {
                _globalSecond = second;
                _globalLines = 0;
            }
            return ++_globalLines <= GlobalLinesPerSecond;
        }
    }

    private static void FlushSummaryFromTimer()
    {
        try
        {
            FlushSummary();
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _summaryFailures);
            try
            {
                ConsoleLog.Warning($"packet budget/min summary not written: {exception.GetType().Name}: {exception.Message}");
            }
            catch (Exception)
            {
                // The console itself failed; the next summary line carries the count.
            }
        }
    }

    /// <summary>The summary of the window since the last one, as one line, when there is anything; then a new window.</summary>
    internal static void FlushSummary()
    {
        Interlocked.Increment(ref _epoch);
        var dropped = new long[3];
        var connections = new long[3];
        var hardCloses = new long[3];
        var emptyCloses = new long[3];
        for (var index = 0; index < 3; index++)
        {
            dropped[index] = Interlocked.Exchange(ref SummaryDropped[index], 0);
            connections[index] = Interlocked.Exchange(ref SummaryConnections[index], 0);
            hardCloses[index] = Interlocked.Exchange(ref SummaryHardCloses[index], 0);
            emptyCloses[index] = Interlocked.Exchange(ref SummaryEmptyCloses[index], 0);
        }
        var suppressed = Interlocked.Exchange(ref _summarySuppressed, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (dropped.Sum() == 0 && hardCloses.Sum() == 0 && emptyCloses.Sum() == 0 && suppressed == 0 && failures == 0)
            return;
        var line = new StringBuilder("packet budget/min:");
        for (var index = 0; index < 3; index++)
        {
            if (dropped[index] == 0 && hardCloses[index] == 0 && emptyCloses[index] == 0)
                continue;
            line.Append($" {Names[index]} dropped {dropped[index]} on {connections[index]} connection(s), closed " +
                $"{hardCloses[index]} over {HardFactor}x within {HardWindow.TotalSeconds:0} s and {emptyCloses[index]} not droppable;");
        }
        line.Append($" {suppressed} lines over {GlobalLinesPerSecond}/s");
        if (failures > 0)
            line.Append($", {failures} summaries not written");
        line.Append(" (packetBudget)");
        ConsoleLog.Warning(line.ToString());
    }

    private static string OpcodeText(int opcode) => opcode switch
    {
        < 0 => "(no opcode)",
        PacketFaults.ReportKey => "0x65xx",
        _ => $"0x{opcode:X4}",
    };

    /// <summary>One connection's budget; reached through the session object, so it goes with the connection.</summary>
    private sealed class Bucket
    {
        public bool Started;
        public long Tokens;
        public long Reserve;
        public long Refilled;
        public long WindowStart;
        public long Arrivals;
        public long Previous;
        public long Dropped;
        public long LastWarn = long.MinValue / 2;
        public int Suppressed;
        public int Epoch = -1;
    }
}

/// <summary>A connection closed by its packet budget (<see cref="PacketBudget"/>); the read loop's line names it.</summary>
public sealed class PacketBudgetException(string message) : Exception(message);
