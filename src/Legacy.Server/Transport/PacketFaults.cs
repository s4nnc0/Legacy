using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Transport;

/// <summary>The packet boundary of <see cref="FaultContainmentTestingRule"/>.</summary>
public static class PacketFaults
{
    /// <summary>The window of the quarantine, the budget and the summary line.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>Faults of one opcode on one connection within <see cref="Window"/> that put it in quarantine.</summary>
    public const int QuarantineFaults = 3;

    /// <summary>Kept faults within <see cref="Window"/> one connection may have; the next one closes it as under off.</summary>
    public const int Budget = 16;

    /// <summary>
    /// Accounts (a connection before its login counts on its own) on which one opcode and exception type fail within the summary window
    /// before the ERROR line.
    /// </summary>
    public const int SharedFaultAccounts = 5;

    /// <summary>Distinct (service, opcode, type) keys the summary counts one by one; the rest are counted together.</summary>
    public const int SummaryKeys = 256;

    /// <summary>
    /// The key of every Battle class-0x65 report: its second byte is the low byte of the report's own sequence
    /// (<see cref="ClientWorldEventCodec"/>), not a kind, so all reports share one key.
    /// </summary>
    internal const int ReportKey = 0x6500;

    /// <summary>Opcodes one connection's ledger remembers at most.</summary>
    internal const int LedgerOpcodes = 64;

    /// <summary>
    /// Lines per second over all connections for kept faults, quarantines and budget closes; the rest are counted in the summary.
    /// </summary>
    internal const int GlobalWarnsPerSecond = 20;

    private const int MessageLength = 160;
    private static readonly long WindowMilliseconds = (long)Window.TotalMilliseconds;

    private static readonly Regex GameTrailing = new(@"^Game opcode 0x[0-9A-F]{4} left \d+ unread bytes\.$", RegexOptions.CultureInvariant);
    private static readonly Regex BattleTrailing = new(@"^Battle opcode 0x[0-9A-F]{4} has trailing data\.$", RegexOptions.CultureInvariant);
    private static readonly ConditionalWeakTable<object, Ledger> Ledgers = new();
    private static readonly object SummaryGate = new();
    private static readonly object TimerGate = new();
    private static readonly Dictionary<(string Service, int Opcode, string Type), SummaryEntry> Summary = [];

    private static volatile bool _active;
    private static FaultContainmentTestingRule _rule = FaultContainmentTestingRule.Off;
    private static volatile StorageFaultsTestingRule _storageRule = StorageFaultsTestingRule.Budget;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static int _summaryOverflow;
    private static int _summaryDropped;
    private static int _summarySuppressed;
    private static int _summaryQuarantines;
    private static int _summaryBudgetCloses;
    private static int _summaryFailures;
    private static long _globalWarnSecond = long.MinValue;
    private static int _globalWarns;
    private static long _kept;
    private static long _dropped;
    private static long _closed;

    [ThreadStatic] private static bool t_inBattle;

    public static FaultContainmentTestingRule Rule => _rule;

    public static StorageFaultsTestingRule StorageRule => _storageRule;

    /// <summary>The first test of every hook: false under off.</summary>
    public static bool Active => _active;

    /// <summary>True on this thread while <see cref="TryBattle"/> runs the processor a second time (inside the fault boundary).</summary>
    internal static bool InBattle => t_inBattle;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>Kept faults since the start (both services).</summary>
    internal static long Kept => Interlocked.Read(ref _kept);

    /// <summary>Packets dropped before their handler by a quarantine since the start.</summary>
    internal static long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Connections closed by the budget since the start.</summary>
    internal static long Closed => Interlocked.Read(ref _closed);

    public static void Use(FaultContainmentTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.faultContainment must be off or contain; the configuration gives {rule:D}.");
        lock (TimerGate)
        {
            _rule = rule;
            _active = rule == FaultContainmentTestingRule.Contain;
            if (_active)
            {
                _summaryTimer ??= Timers.CreateTimer(static _ => FlushSummaryFromTimer(), null, Window, Window);
            }
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop (systemd, the stop event, Ctrl+C) instead of losing up to 60 s; registered once, outside the
        // timer's lock.
        if (rule == FaultContainmentTestingRule.Contain && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("faults/min", FlushSummary);
        if (!_active)
            FlushSummary();
    }

    public static void UseStorage(StorageFaultsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.storageFaults must be budget or exempt; the configuration gives {rule:D}.");
        _storageRule = rule;
    }

    /// <summary>
    /// Game: runs the packet, keeps a fault the rule keeps, releases <paramref name="sendGate"/> (taken by the caller) in every case and
    /// writes its lines after that.
    /// </summary>
    public static GameProtocolResult Game(
        GameProtocolProcessor processor,
        GameSessionContext session,
        byte[] packet,
        SemaphoreSlim sendGate)
    {
        var opcode = packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : -1;
        var loggedIn = session.CharacterId > 0;
        Exception? fault = null;
        GameProtocolResult result;
        try
        {
            if (IsQuarantined(session, opcode))
                result = GameProtocolResult.None;
            else
                result = processor.Process(session, packet);
        }
        catch (Exception exception) when (KeepsGame(exception, opcode, loggedIn))
        {
            fault = exception;
            result = GameProtocolResult.None;
        }
        finally
        {
            sendGate.Release();
        }
        if (fault is not null)
            Keep(session, "Game", session.ConnectionId, session.AccountId, opcode, packet.Length, fault, quarantine: true);
        return result;
    }

    /// <summary>Battle: the hook at the top of <see cref="BattleProtocolProcessor.Process"/>.</summary>
    public static bool TryBattle(
        BattleProtocolProcessor processor,
        BattleSessionContext session,
        ReadOnlySpan<byte> packet,
        out BattleProtocolResult result)
    {
        if (t_inBattle)
        {
            result = BattleProtocolResult.None;
            return false;
        }
        ArgumentNullException.ThrowIfNull(session);
        var key = BattleKey(packet);
        var report = key == ReportKey;
        var admitted = session.Admission is not null;
        // A class-0x65 report of an Arena seat is applied inside its match's lock.
        var arenaSeat = report && session.Admission is { } admission && ArenaBattleRegistry.TryGet(admission, out _, out _);
        var length = packet.Length;
        Exception? fault = null;
        t_inBattle = true;
        try
        {
            if (IsQuarantined(session, key))
                result = BattleProtocolResult.None;
            else
                result = processor.Process(session, packet);
        }
        catch (Exception exception) when (KeepsBattle(exception, key, report, admitted, arenaSeat))
        {
            fault = exception;
            result = BattleProtocolResult.None;
        }
        finally
        {
            t_inBattle = false;
        }
        if (fault is not null)
            KeepBattle(session, key, length, fault);
        return true;
    }

    /// <summary>The ledger key of a Battle packet: <see cref="ReportKey"/> for every class-0x65 report, else its opcode.</summary>
    internal static int BattleKey(ReadOnlySpan<byte> packet) =>
        packet.IsEmpty ? -1 : packet[0] == 0x65 ? ReportKey : packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : -1;

    /// <summary>A kept Battle fault under <paramref name="key"/> (<see cref="BattleKey"/>); reports are never quarantined.</summary>
    internal static void KeepBattle(BattleSessionContext session, int key, int length, Exception fault) =>
        Keep(session, "Battle", session.ConnectionId, session.Admission?.AccountId ?? 0, key, length, fault, quarantine: key != ReportKey);

    /// <summary>The Game classification: true keeps the fault on the connection.</summary>
    internal static bool KeepsGame(Exception exception, int opcode, bool loggedIn)
    {
        if (IsFatal(exception))
            return false;
        if (!loggedIn && opcode != (int)GameOpcode.Heartbeat)
            return false;
        if (IsSceneChange(opcode))
            return false;
        return !(exception is InvalidDataException && GameTrailing.IsMatch(exception.Message));
    }

    /// <summary>The Battle classification: true keeps the fault on the connection.</summary>
    internal static bool KeepsBattle(Exception exception, int opcode, bool report, bool admitted, bool arenaSeat)
    {
        if (IsFatal(exception) || !admitted || report && arenaSeat)
            return false;
        if (!report && opcode != (int)BattleOpcode.ClientProtocolReport && opcode != (int)BattleOpcode.PostAuthenticationReady)
            return false;
        return !(exception is InvalidDataException && BattleTrailing.IsMatch(exception.Message));
    }

    /// <summary>00:01 login, 03:01 room state, 03:0A sync, 0B:10 scene load, 0B:11 scene finalization and 13:01 Results exit.</summary>
    internal static bool IsSceneChange(int opcode) => opcode is
        (int)GameOpcode.Login or (int)GameOpcode.RoomState or (int)GameOpcode.GameSync or
        (int)GameOpcode.SceneLoad or (int)GameOpcode.SceneFinalization or (int)GameOpcode.BattleResultsExit;

    /// <summary>A storage failure: an <see cref="IOException"/> of exactly that type, or one wrapped once.</summary>
    internal static bool IsStorage(Exception fault) =>
        fault.GetType() == typeof(IOException) || fault.InnerException?.GetType() == typeof(IOException);

    private static bool IsFatal(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException or ObjectDisposedException or OutOfMemoryException or
                InsufficientExecutionStackException)
                return true;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    if (IsFatal(inner))
                        return true;
                }
                return false;
            }
        }
        return false;
    }

    private static bool IsQuarantined(object session, int opcode)
    {
        if (!Ledgers.TryGetValue(session, out var ledger))
            return false;
        var now = Clock();
        // Without the lock: no opcode of this connection is quarantined past this time.
        if (Volatile.Read(ref ledger.QuarantineEnd) <= now)
            return false;
        lock (ledger)
        {
            if (!ledger.Opcodes.TryGetValue(opcode, out var state) || state.QuarantinedUntil <= now)
                return false;
            state.Dropped++;
        }
        Interlocked.Increment(ref _dropped);
        Interlocked.Increment(ref _summaryDropped);
        return true;
    }

    private static void Keep(object session, string service, long connectionId, long account, int opcode, int length, Exception fault,
        bool quarantine)
    {
        var now = Clock();
        var storage = IsStorage(fault);
        var counted = !storage || _storageRule == StorageFaultsTestingRule.Budget;
        var ledger = Ledgers.GetValue(session, static _ => new Ledger());
        bool overBudget = false, quarantined = false, warn;
        int faults, suppressed;
        lock (ledger)
        {
            Trim(ledger.Faults, now);
            if (counted)
            {
                ledger.Faults.Enqueue(now);
                overBudget = ledger.Faults.Count > Budget;
                if (quarantine && TryOpcode(ledger, opcode, now, out var state))
                {
                    Trim(state.Times, now);
                    state.Times.Enqueue(now);
                    if (state.Times.Count >= QuarantineFaults && state.QuarantinedUntil <= now)
                    {
                        state.QuarantinedUntil = now + WindowMilliseconds;
                        state.Times.Clear();
                        if (state.QuarantinedUntil > ledger.QuarantineEnd)
                            Volatile.Write(ref ledger.QuarantineEnd, state.QuarantinedUntil);
                        quarantined = true;
                    }
                }
            }
            faults = ledger.Faults.Count;
            warn = now - ledger.LastWarn >= 1000;
            if (warn)
            {
                suppressed = ledger.Suppressed;
                ledger.Suppressed = 0;
                ledger.LastWarn = now;
            }
            else
            {
                suppressed = 0;
                ledger.Suppressed++;
            }
        }
        Interlocked.Increment(ref _kept);
        var type = fault.GetType().Name;
        var shared = CountShared(service, opcode, type, account > 0 ? account : -connectionId, fault is not InvalidDataException);
        var name = $"{service}[{connectionId}] {OpcodeText(opcode)} ({length} B)";
        if (overBudget)
        {
            Interlocked.Increment(ref _closed);
            Interlocked.Increment(ref _summaryBudgetCloses);
            if (TryGlobalWarn(now))
                ConsoleLog.Warning($"{name} fault budget: {faults} faults kept within {Window.TotalSeconds:0} s; the connection " +
                    $"closes as under off; last: {Describe(fault)} (faultContainment)");
            else
                Interlocked.Increment(ref _summarySuppressed);
            ExceptionDispatchInfo.Throw(fault);
        }
        if (warn && !TryGlobalWarn(now))
        {
            warn = false;
            Interlocked.Increment(ref _summarySuppressed);
        }
        if (warn)
            ConsoleLog.Warning($"{name} not answered: {Describe(fault)} (faultContainment" +
                (storage ? counted ? ", storage" : ", storage, not counted" : "") +
                (suppressed > 0 ? $"; {suppressed} more on this connection since the last line" : "") + ")");
        if (quarantined)
        {
            Interlocked.Increment(ref _summaryQuarantines);
            if (TryGlobalWarn(now))
                ConsoleLog.Warning($"{name} quarantined for {Window.TotalSeconds:0} s after {QuarantineFaults} faults within " +
                    $"{Window.TotalSeconds:0} s: this connection's packets of that opcode are dropped unanswered (faultContainment)");
            else
                Interlocked.Increment(ref _summarySuppressed);
        }
        if (shared)
            ConsoleLog.Error($"{service} {OpcodeText(opcode)} {type} failed for {SharedFaultAccounts} accounts within a " +
                "minute: a shared state may be wrong; each connection keeps its own budget (faultContainment)");
    }

    /// <summary>Counts the fault for the summary.</summary>
    private static bool CountShared(string service, int opcode, string type, long who, bool eligible)
    {
        lock (SummaryGate)
        {
            var key = (service, opcode, type);
            if (!Summary.TryGetValue(key, out var entry))
            {
                if (Summary.Count >= SummaryKeys)
                {
                    _summaryOverflow++;
                    return false;
                }
                entry = new SummaryEntry();
                Summary[key] = entry;
            }
            entry.Count++;
            if (!eligible || entry.Errored || entry.Accounts.Count >= SharedFaultAccounts)
                return false;
            entry.Accounts.Add(who);
            if (entry.Accounts.Count < SharedFaultAccounts)
                return false;
            entry.Errored = true;
            return true;
        }
    }

    private static bool TryGlobalWarn(long now)
    {
        var second = now / 1000;
        lock (SummaryGate)
        {
            if (second != _globalWarnSecond)
            {
                _globalWarnSecond = second;
                _globalWarns = 0;
            }
            return ++_globalWarns <= GlobalWarnsPerSecond;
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
                ConsoleLog.Warning($"faults/min summary not written: {exception.GetType().Name}: {exception.Message}");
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
        List<((string Service, int Opcode, string Type) Key, int Count)> counts;
        int overflow;
        lock (SummaryGate)
        {
            counts = [.. Summary.Select(pair => (pair.Key, pair.Value.Count))];
            overflow = _summaryOverflow;
            Summary.Clear();
            _summaryOverflow = 0;
        }
        var dropped = Interlocked.Exchange(ref _summaryDropped, 0);
        var suppressed = Interlocked.Exchange(ref _summarySuppressed, 0);
        var quarantines = Interlocked.Exchange(ref _summaryQuarantines, 0);
        var budgetCloses = Interlocked.Exchange(ref _summaryBudgetCloses, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (counts.Count == 0 && overflow == 0 && dropped == 0 && suppressed == 0 && quarantines == 0 && budgetCloses == 0 &&
            failures == 0)
            return;
        var line = new StringBuilder("faults/min:");
        foreach (var (key, count) in counts.OrderByDescending(item => item.Count).Take(32))
            line.Append($" {key.Service} {OpcodeText(key.Opcode)} {key.Type} x{count},");
        if (counts.Count > 32)
            line.Append($" {counts.Count - 32} more keys,");
        if (overflow > 0)
            line.Append($" {overflow} beyond {SummaryKeys} keys,");
        line.Append($" dropped {dropped} (quarantine), {suppressed} lines over {GlobalWarnsPerSecond}/s");
        if (quarantines > 0)
            line.Append($", {quarantines} quarantines");
        if (budgetCloses > 0)
            line.Append($", {budgetCloses} closed by the budget");
        if (failures > 0)
            line.Append($", {failures} summaries not written");
        line.Append(" (faultContainment)");
        ConsoleLog.Warning(line.ToString());
    }

    private static bool TryOpcode(Ledger ledger, int opcode, long now, out OpcodeState state)
    {
        if (ledger.Opcodes.TryGetValue(opcode, out state!))
            return true;
        if (ledger.Opcodes.Count >= LedgerOpcodes)
        {
            foreach (var (key, old) in ledger.Opcodes.ToArray())
            {
                Trim(old.Times, now);
                if (old.QuarantinedUntil <= now && old.Times.Count == 0)
                    ledger.Opcodes.Remove(key);
            }
            if (ledger.Opcodes.Count >= LedgerOpcodes)
                return false;
        }
        state = new OpcodeState();
        ledger.Opcodes[opcode] = state;
        return true;
    }

    private static void Trim(Queue<long> times, long now)
    {
        var oldest = now - WindowMilliseconds;
        while (times.Count > 0 && times.Peek() <= oldest)
            times.Dequeue();
    }

    private static string OpcodeText(int opcode) => opcode switch
    {
        < 0 => "(no opcode)",
        ReportKey => "0x65xx",
        _ => $"0x{opcode:X4}",
    };

    private static string Describe(Exception fault)
    {
        var message = fault.Message;
        if (message.Length > MessageLength)
            message = message[..MessageLength] + "...";
        var text = new StringBuilder(message.Length);
        foreach (var character in message)
            text.Append(char.IsControl(character) ? ' ' : character);
        var site = fault.TargetSite is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "?";
        return $"{fault.GetType().Name}: {text} @ {site}";
    }

    /// <summary>One connection's faults; reached through the session object, so it goes with the connection.</summary>
    private sealed class Ledger
    {
        public readonly Queue<long> Faults = new();
        public readonly Dictionary<int, OpcodeState> Opcodes = [];
        public long LastWarn = long.MinValue / 2;
        public int Suppressed;

        /// <summary>The latest end of a quarantine of this connection, read without the lock.</summary>
        public long QuarantineEnd = long.MinValue;
    }

    private sealed class OpcodeState
    {
        public readonly Queue<long> Times = new();
        public long QuarantinedUntil = long.MinValue;
        public int Dropped;
    }

    private sealed class SummaryEntry
    {
        public readonly HashSet<long> Accounts = [];
        public int Count;
        public bool Errored;
    }
}
