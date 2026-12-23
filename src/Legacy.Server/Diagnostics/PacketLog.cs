using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Game;
using Legacy.Server.World;

namespace Legacy.Server.Diagnostics;

public static class PacketLog
{
    public static PacketLogTestingRule Rule { get; private set; } = PacketLogTestingRule.All;

    public static void Use(PacketLogTestingRule rule) =>
        Rule = Enum.IsDefined(rule) ? rule : throw new InvalidDataException($"testing.packetLog has an unknown value ({(int)rule}).");

    /// <summary>Whether the Battle service writes its "handled" line for this packet.</summary>
    public static bool Battle(ReadOnlySpan<byte> packet) =>
        Rule == PacketLogTestingRule.All || packet.Length == 0 || packet[0] != 0x65;

    public const int LinesPerMinute = 300;

    /// <summary>Lines for requests no handler knows that one connection may write within <see cref="Window"/> (bounded).</summary>
    public const int UnknownLinesPerMinute = 20;

    /// <summary>Bytes of such a request's body the line shows in hex (bounded); the client's own are a few bytes long.</summary>
    public const int UnknownBytes = 64;

    /// <summary>The window of the per-connection limits and the summary line's period.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>Warning lines a second over all connections (log budget reached); the rest are counted in the summary.</summary>
    internal const int GlobalWarnsPerSecond = 20;

    /// <summary>
    /// The Game opcodes without a line under quiet: 01:01 heartbeat, 03:0C/03:0D walking, 03:0F/03:10/03:11/03:30 a body's records, 08:09 a
    /// room list page: most Game packets.
    /// </summary>
    internal static readonly int[] QuietOpcodes = [0x0101, 0x030C, 0x030D, 0x030F, 0x0310, 0x0311, 0x0330, 0x0809];

    private static readonly long WindowMilliseconds = (long)Window.TotalMilliseconds;
    private static readonly ConditionalWeakTable<object, Ledger> Ledgers = new();
    private static readonly object TimerGate = new();
    private static readonly object WarnGate = new();
    private static readonly long[] QuietCounts = new long[QuietOpcodes.Length];

    private static volatile bool _gameQuiet;
    private static volatile bool _budget;
    private static volatile bool _unknownBounded;
    private static GamePacketLogTestingRule _gameRule = GamePacketLogTestingRule.All;
    private static LogBudgetTestingRule _budgetRule = LogBudgetTestingRule.None;
    private static UnknownOpcodesTestingRule _unknownRule = UnknownOpcodesTestingRule.ProbeLog;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static int _epoch;
    private static long _overGame;
    private static long _overBattle;
    private static long _overConnections;
    private static long _unknownSkipped;
    private static long _unknownClosed;
    private static long _unknownClosedWindow;
    private static long _warnsSuppressed;
    private static long _summaryFailures;
    private static long _warnSecond = long.MinValue;
    private static int _warns;

    [ThreadStatic] private static WeakReference<GameSessionContext>? t_game;
    [ThreadStatic] private static List<string>? t_pending;

    public static GamePacketLogTestingRule GameRule => _gameRule;

    public static LogBudgetTestingRule BudgetRule => _budgetRule;

    public static UnknownOpcodesTestingRule UnknownRule => _unknownRule;

    /// <summary>The Game service's hook.</summary>
    public static bool GameActive => _gameQuiet || _budget || _unknownBounded;

    /// <summary>Unknown-request lines one thread holds at most until its packet's send gate is released; the rest are counted.</summary>
    internal const int PendingLimit = 4;

    /// <summary>The Battle service's hook.</summary>
    public static bool BattleActive => _budget;

    /// <summary>The Game processor's hooks: true under <see cref="UnknownOpcodesTestingRule.Bounded"/>.</summary>
    public static bool UnknownBounded => _unknownBounded;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    public static void UseGame(GamePacketLogTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.gamePacketLog must be all or quiet; the configuration gives {rule:D}.");
        _gameRule = rule;
        _gameQuiet = rule == GamePacketLogTestingRule.Quiet;
        RefreshTimer();
    }

    public static void UseBudget(LogBudgetTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.logBudget must be none or perConnection; the configuration gives {rule:D}.");
        _budgetRule = rule;
        _budget = rule == LogBudgetTestingRule.PerConnection;
        RefreshTimer();
    }

    public static void UseUnknown(UnknownOpcodesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.unknownOpcodes must be probeLog or bounded; the configuration gives {rule:D}.");
        _unknownRule = rule;
        _unknownBounded = rule == UnknownOpcodesTestingRule.Bounded;
        RefreshTimer();
    }

    private static void RefreshTimer()
    {
        bool any;
        lock (TimerGate)
        {
            any = _gameQuiet || _budget || _unknownBounded;
            if (any)
            {
                _summaryTimer ??= Timers.CreateTimer(static _ => FlushSummaryFromTimer(), null, Window, Window);
            }
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop instead of losing up to 60 s (registered once, outside the timer's lock).
        if (any && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("packet log/min", FlushSummary);
        if (!any)
            FlushSummary();
    }

    public static void Game(GameSessionContext session, long clientId, ushort opcode, int length, int frames)
    {
        ArgumentNullException.ThrowIfNull(session);
        FlushPending();
        if (_gameQuiet && QuietIndex(opcode) is var quiet and >= 0)
        {
            Interlocked.Increment(ref QuietCounts[quiet]);
            return;
        }
        if (_budget && !TakeLine(session, "Game", clientId, QuietIndex(opcode) >= 0, ref _overGame))
            return;
        ConsoleLog.Info($"Game[{clientId}] handled 0x{opcode:X4} ({length} bytes, " +
            $"{frames} outbound frame(s)).");
    }

    public static void BattleLine(BattleSessionContext session, long clientId, ReadOnlySpan<byte> packet, ushort opcode, int responses)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!((packet.Length == 0 || packet[0] != 0x65 || responses > 0) && Battle(packet)))
            return;
        if (_budget && !TakeLine(session, "Battle", clientId, packet.Length > 0 && packet[0] == 0x65, ref _overBattle))
            return;
        ConsoleLog.Info($"Battle[{clientId}] handled 0x{opcode:X4} ({packet.Length} bytes, " +
            $"{responses} response packet(s)).");
    }

    /// <summary>The Game processor's first line under bounded: the connection the next unknown request belongs to.</summary>
    public static void Enter(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (t_game is { } current)
            current.SetTarget(session);
        else
            t_game = new WeakReference<GameSessionContext>(session);
    }

    /// <summary>
    /// A Game request no handler knows, under bounded: before the login it closes the connection (the exception of an unsupported opcode).
    /// </summary>
    public static void Unknown(ushort opcode, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        GameSessionContext? session = null;
        _ = t_game?.TryGetTarget(out session);
        if (session is { CharacterId: <= 0 })
        {
            Interlocked.Increment(ref _unknownClosed);
            Interlocked.Increment(ref _unknownClosedWindow);
            throw new InvalidDataException($"Unsupported Game opcode 0x{opcode:X4} before the login.");
        }
        if (HoldSlot(session) is not { } pending)
            return;
        var shown = body.Length <= UnknownBytes ? Convert.ToHexString(body) : Convert.ToHexString(body, 0, UnknownBytes) + "...";
        pending.Add($"Game[{(session is null ? "?" : session.ConnectionId.ToString())}] [trace] swallowed 0x{opcode:X4} " +
            $"({body.Length} bytes{(body.Length > UnknownBytes ? $", the first {UnknownBytes} shown" : "")}): {shown} (unknownOpcodes)");
    }

    public static bool PanelUnknown(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!MarketPanelPolicy.YieldsUnknown || packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (Enum.IsDefined((GameOpcode)opcode) || !CityMarketServices.TryGetOpenPanel(session, world, out var task))
            return false;
        if (HoldSlot(session) is not { } pending)
            return true;
        var shown = packet.Length <= UnknownBytes ? Convert.ToHexString(packet) : Convert.ToHexString(packet[..UnknownBytes]) + "...";
        pending.Add($"Game[{session.ConnectionId}] Market panel task {task} sent unknown request 0x{opcode:X4} ({packet.Length} bytes" +
            $"{(packet.Length > UnknownBytes ? $", the first {UnknownBytes} shown" : "")}), left unanswered: {shown} (unknownOpcodes)");
        return true;
    }

    /// <summary>
    /// The list an unknown-request line is held in, or null when the line is left out (counted): the connection's per-minute limit, or this
    /// thread already holds <see cref="PendingLimit"/> lines.
    /// </summary>
    private static List<string>? HoldSlot(GameSessionContext? session)
    {
        if (session is not null && !TakeUnknown(session))
        {
            Interlocked.Increment(ref _unknownSkipped);
            return null;
        }
        var pending = t_pending ??= new List<string>(PendingLimit);
        if (pending.Count >= PendingLimit)
        {
            Interlocked.Increment(ref _unknownSkipped);
            return null;
        }
        return pending;
    }

    /// <summary>Writes the unknown-request lines this thread holds, as warnings, in their order.</summary>
    public static void FlushPending()
    {
        var pending = t_pending;
        if (pending is null || pending.Count == 0)
            return;
        var lines = pending.ToArray();
        pending.Clear();
        foreach (var line in lines)
            ConsoleLog.Warning(line);
    }

    private static int QuietIndex(ushort opcode) => Array.IndexOf(QuietOpcodes, (int)opcode);

    private static bool TakeLine(object session, string service, long clientId, bool frequent, ref long over)
    {
        var now = Clock();
        var epoch = Volatile.Read(ref _epoch);
        var ledger = Ledgers.GetValue(session, static _ => new Ledger());
        bool warn = false, newInWindow = false;
        lock (ledger)
        {
            if (!ledger.Started || now - ledger.WindowStart >= WindowMilliseconds)
            {
                ledger.Started = true;
                ledger.WindowStart = now;
                ledger.Lines = 0;
                ledger.Warned = false;
                ledger.FrequentLines = 0;
                ledger.FrequentWarned = false;
            }
            if (frequent ? ledger.FrequentLines < LinesPerMinute : ledger.Lines < LinesPerMinute)
            {
                if (frequent)
                    ledger.FrequentLines++;
                else
                    ledger.Lines++;
                return true;
            }
            if (frequent ? !ledger.FrequentWarned : !ledger.Warned)
            {
                if (frequent)
                    ledger.FrequentWarned = true;
                else
                    ledger.Warned = true;
                warn = true;
            }
            if (ledger.OverEpoch != epoch)
            {
                ledger.OverEpoch = epoch;
                newInWindow = true;
            }
        }
        Interlocked.Increment(ref over);
        if (newInWindow)
            Interlocked.Increment(ref _overConnections);
        if (warn && !TryWarn(now))
        {
            warn = false;
            Interlocked.Increment(ref _warnsSuppressed);
        }
        if (warn)
            ConsoleLog.Warning($"{service}[{clientId}] log budget: {LinesPerMinute} per-packet lines within " +
                $"{Window.TotalSeconds:0} s{(frequent ? " of its frequent packets" : "")}; this connection's further " +
                $"{(frequent ? "frequent " : "")}per-packet lines are counted, not written, until its next minute (logBudget)");
        return false;
    }

    private static bool TakeUnknown(object session)
    {
        var now = Clock();
        var ledger = Ledgers.GetValue(session, static _ => new Ledger());
        lock (ledger)
        {
            if (!ledger.UnknownStarted || now - ledger.UnknownWindowStart >= WindowMilliseconds)
            {
                ledger.UnknownStarted = true;
                ledger.UnknownWindowStart = now;
                ledger.UnknownLines = 0;
            }
            if (ledger.UnknownLines >= UnknownLinesPerMinute)
                return false;
            ledger.UnknownLines++;
            return true;
        }
    }

    private static bool TryWarn(long now)
    {
        var second = now / 1000;
        lock (WarnGate)
        {
            if (second != _warnSecond)
            {
                _warnSecond = second;
                _warns = 0;
            }
            return ++_warns <= GlobalWarnsPerSecond;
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
                ConsoleLog.Warning($"packet log/min summary not written: {exception.GetType().Name}: {exception.Message}");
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
        var quiet = new long[QuietCounts.Length];
        for (var index = 0; index < quiet.Length; index++)
            quiet[index] = Interlocked.Exchange(ref QuietCounts[index], 0);
        var overGame = Interlocked.Exchange(ref _overGame, 0);
        var overBattle = Interlocked.Exchange(ref _overBattle, 0);
        var overConnections = Interlocked.Exchange(ref _overConnections, 0);
        var unknownSkipped = Interlocked.Exchange(ref _unknownSkipped, 0);
        var unknownClosed = Interlocked.Exchange(ref _unknownClosedWindow, 0);
        var warnsSuppressed = Interlocked.Exchange(ref _warnsSuppressed, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (quiet.Sum() == 0 && overGame == 0 && overBattle == 0 && unknownSkipped == 0 && unknownClosed == 0 &&
            warnsSuppressed == 0 && failures == 0)
            return;
        var line = new StringBuilder("packet log/min:");
        if (quiet.Sum() > 0)
        {
            line.Append(" no line (gamePacketLog quiet)");
            foreach (var index in Enumerable.Range(0, quiet.Length).Where(index => quiet[index] > 0).OrderByDescending(index => quiet[index]))
                line.Append($" 0x{QuietOpcodes[index]:X4} x{quiet[index]},");
        }
        if (overGame > 0 || overBattle > 0)
            line.Append($" over the log budget Game {overGame} and Battle {overBattle} lines on {overConnections} connection(s),");
        if (unknownSkipped > 0 || unknownClosed > 0)
            line.Append($" unknown requests {unknownSkipped} lines left out and {unknownClosed} closed before the login,");
        line.Append($" {warnsSuppressed} lines over {GlobalWarnsPerSecond}/s");
        if (failures > 0)
            line.Append($", {failures} summaries not written");
        line.Append(" (gamePacketLog, logBudget, unknownOpcodes)");
        ConsoleLog.Info(line.ToString());
    }

    /// <summary>One connection's line counters; reached through the session object, so it goes with the connection.</summary>
    private sealed class Ledger
    {
        public bool Started;
        public long WindowStart;
        public int Lines;
        public bool Warned;
        public int FrequentLines;
        public bool FrequentWarned;
        public int OverEpoch = -1;
        public bool UnknownStarted;
        public long UnknownWindowStart;
        public int UnknownLines;
    }
}
