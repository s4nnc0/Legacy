using System.Collections.Concurrent;
using System.Text;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

public static class LogLineBudget
{
    /// <summary>At most one line of a kind in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>How often the lines left out in the period are written as one line, when there are any.</summary>
    public static readonly TimeSpan SummaryPeriod = TimeSpan.FromSeconds(60);

    /// <summary>The WARN lines of every kind together that one <see cref="LinePeriod"/> writes, at most.</summary>
    public const int LinesPerSecond = 20;

    /// <summary>The characters of a kind, at most (the server's own text of a line comes first).</summary>
    public const int KindLength = 64;

    /// <summary>The characters of a match's or a launch's id as the server writes it (8-4-4-4-12 hex digits).</summary>
    private const int GuidLength = 36;

    /// <summary>The kinds kept, at most; a new kind past it forgets them all (their counts stay in the summary).</summary>
    public const int Capacity = 4096;

    /// <summary>The WARN lines written always, taking no line of the period.</summary>
    internal static readonly string[] KeptKinds =
    [
        "Battle link", "Battle process", "Battle role", "Battle spill", "Storage:", "Persistence:", "Status file", "systemd",
        "Configuration check", "Test period", "Arena match #: records ", "Arena match #: the Results return",
        "Arena match #: the result queue", "Campaign battle #: the ", "Campaign results:", "Battle[#] Campaign record was not saved",
        "Battle[#] Campaign Results return", "Battle[#] quest #: the Results return", "Game[#] Results departure",
        "Game[#] House return lease refused after Arena", "Game: a Results presence",
    ];

    private static readonly ConcurrentDictionary<string, Kind> Kinds = new(StringComparer.Ordinal);
    private static readonly object TimerGate = new();
    private static readonly object PeriodGate = new();
    private static volatile LogLineBudgetTestingRule _rule = LogLineBudgetTestingRule.Off;
    private static ITimer? _summaryTimer;
    private static int _kindCount;
    private static long _periodStart = long.MinValue;
    private static int _periodLines;
    private static long _leftOut;
    private static long _windowByKind;
    private static long _windowByTotal;
    private static long _summaryFailures;
    [ThreadStatic] private static bool _summaryLine;

    public static LogLineBudgetTestingRule Rule => _rule;

    /// <summary>The first test of the hook in <see cref="ConsoleLog"/>: false under Off.</summary>
    public static bool Active => _rule == LogLineBudgetTestingRule.PerSource;

    /// <summary>WARN lines left out since the start.</summary>
    public static long LeftOut => Interlocked.Read(ref _leftOut);

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>The rule of every line written afterwards; a value outside the enum is refused.</summary>
    public static void Use(LogLineBudgetTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.logLineBudget must be off or perSource; the configuration gives {rule:D}.");
        lock (TimerGate)
        {
            _rule = rule;
            if (rule == LogLineBudgetTestingRule.PerSource)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, SummaryPeriod, SummaryPeriod);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        if (rule == LogLineBudgetTestingRule.PerSource)
            ExitSummaries.Register("log line budget/min", Summarize);
    }

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string StartLine(LogLineBudgetTestingRule rule) =>
        $"Log line budget: {rule} (" + (rule == LogLineBudgetTestingRule.PerSource
            ? $"at most one WARN line of each kind every {LinePeriod.TotalSeconds:0} s and {LinesPerSecond} of every kind together " +
              $"(a kind is the line's text before its first quote, an id or a token that starts with a digit as #, at most {KindLength} " +
              "characters); a line left out is counted and the next line of its kind names how many, a summary every " +
              $"{SummaryPeriod.TotalSeconds:0} s; INFO, OK and FAIL lines are not budgeted, nor the warnings " +
              "of the Battle process and its link, storage, status file, systemd, configuration check, a battle's records and Results"
            : "every warning line is written") + ").";

    /// <summary>The hook of <see cref="ConsoleLog"/>: for a WARN line, whether it must not be written now.</summary>
    public static bool Suppresses(string level, ref string message)
    {
        if (level != "WARN" || _summaryLine)
            return false;
        var name = SourceOf(message, KindOf(message));
        if (IsKept(name))
            return false;
        if (!Kinds.TryGetValue(name, out var kind))
        {
            if (Volatile.Read(ref _kindCount) >= Capacity)
                Forget();
            // Counted only when this call added it: two threads with one new kind make one entry.
            var added = new Kind();
            kind = Kinds.GetOrAdd(name, added);
            if (ReferenceEquals(kind, added))
                Interlocked.Increment(ref _kindCount);
        }
        var now = Clock();
        long hidden;
        lock (kind)
        {
            if (now - kind.LastLine < (long)LinePeriod.TotalMilliseconds)
            {
                LeaveOut(kind, ref _windowByKind);
                return true;
            }
            if (!TakePeriodLine(now))
            {
                LeaveOut(kind, ref _windowByTotal);
                return true;
            }
            kind.LastLine = now;
            hidden = kind.Hidden;
            kind.Hidden = 0;
        }
        if (hidden > 0)
            message += $" ({hidden} more line(s) of this kind left out before it; logLineBudget)";
        return false;
    }

    /// <summary>Whether a kind is one of <see cref="KeptKinds"/>.</summary>
    internal static bool IsKept(string kind)
    {
        foreach (var kept in KeptKinds)
            if (kind.StartsWith(kept, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>The kind of a line.</summary>
    internal static string KindOf(string message)
    {
        var end = message.IndexOf('"');
        if (end < 0)
            end = message.Length;
        var builder = new StringBuilder(Math.Min(end, KindLength));
        for (var index = 0; index < end && builder.Length < KindLength; index++)
        {
            var character = message[index];
            if (IsGuidAt(message, index, end))
            {
                builder.Append('#');
                index += GuidLength - 1;
                continue;
            }
            if (!char.IsAsciiDigit(character))
            {
                builder.Append(character);
                continue;
            }
            builder.Append('#');
            while (index + 1 < end && char.IsAsciiLetterOrDigit(message[index + 1]))
                index++;
        }
        return builder.ToString();
    }

    /// <summary>The kind a line is counted under.</summary>
    internal static string SourceOf(string message, string kind) =>
        kind.IndexOf("[#] client crash report", StringComparison.Ordinal) is > 0 and <= 6
            ? message[..(message.IndexOf(']') + 1)] + " client crash report"
            : kind;

    /// <summary>Whether a whole id (8-4-4-4-12 hex digits, no letter or digit next to it) starts at <paramref name="index"/>.</summary>
    private static bool IsGuidAt(string message, int index, int end)
    {
        var after = index + GuidLength;
        if (after > end || message[index + 8] != '-' || index > 0 && char.IsAsciiLetterOrDigit(message[index - 1]) ||
            after < end && char.IsAsciiLetterOrDigit(message[after]))
            return false;
        for (var offset = 0; offset < GuidLength; offset++)
            if (offset is 8 or 13 or 18 or 23 ? message[index + offset] != '-' : !char.IsAsciiHexDigit(message[index + offset]))
                return false;
        return true;
    }

    /// <summary>The lines left out in the period, as one line when there are any (the summary timer's work).</summary>
    internal static void Summarize()
    {
        var byKind = Interlocked.Exchange(ref _windowByKind, 0);
        var byTotal = Interlocked.Exchange(ref _windowByTotal, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        var kinds = 0;
        long most = 0;
        string? top = null;
        foreach (var (name, kind) in Kinds)
        {
            long hidden;
            lock (kind)
            {
                hidden = kind.WindowHidden;
                kind.WindowHidden = 0;
            }
            if (hidden == 0)
                continue;
            kinds++;
            if (hidden > most || hidden == most && string.CompareOrdinal(name, top) < 0)
            {
                most = hidden;
                top = name;
            }
        }
        if (byKind + byTotal == 0 && failures == 0)
            return;
        SummaryLine($"Log line budget: {byKind + byTotal} WARN line(s) of {kinds} kind(s) left out in the last " +
            $"{SummaryPeriod.TotalSeconds:0} s ({byKind} over one a second of their kind, {byTotal} over {LinesPerSecond} a second " +
            "in all" + (top is null ? "" : $"; the most, {most}, of the kind '{LogEscape.Apply(top)}'") + $"); {LeftOut} since the start " +
            "(logLineBudget" + (failures > 0 ? $"; {failures} summaries not written" : "") + ").");
    }

    internal static void Reset()
    {
        Kinds.Clear();
        Volatile.Write(ref _kindCount, 0);
        lock (PeriodGate)
        {
            _periodStart = long.MinValue;
            _periodLines = 0;
        }
        Interlocked.Exchange(ref _leftOut, 0);
        Interlocked.Exchange(ref _windowByKind, 0);
        Interlocked.Exchange(ref _windowByTotal, 0);
        Interlocked.Exchange(ref _summaryFailures, 0);
    }

    private static void LeaveOut(Kind kind, ref long window)
    {
        kind.Hidden++;
        kind.WindowHidden++;
        Interlocked.Increment(ref _leftOut);
        Interlocked.Increment(ref window);
    }

    /// <summary>One line of the period's <see cref="LinesPerSecond"/>, or false when they are spent.</summary>
    private static bool TakePeriodLine(long now)
    {
        lock (PeriodGate)
        {
            if (_periodStart == long.MinValue || now - _periodStart >= (long)LinePeriod.TotalMilliseconds)
            {
                _periodStart = now;
                _periodLines = 0;
            }
            if (_periodLines >= LinesPerSecond)
                return false;
            _periodLines++;
            return true;
        }
    }

    private static void Forget()
    {
        Kinds.Clear();
        Volatile.Write(ref _kindCount, 0);
    }

    /// <summary>The summary's line: never budgeted itself (its thread is marked while it is written).</summary>
    private static void SummaryLine(string line)
    {
        _summaryLine = true;
        try
        {
            LastChance.GuardedLine(error: false, line);
        }
        finally
        {
            _summaryLine = false;
        }
    }

    private static void SummaryFromTimer()
    {
        try
        {
            Summarize();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _summaryFailures);
            SummaryLine($"Log line budget summary failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private sealed class Kind
    {
        public long LastLine = long.MinValue / 2;
        public long Hidden;
        public long WindowHidden;
    }
}
