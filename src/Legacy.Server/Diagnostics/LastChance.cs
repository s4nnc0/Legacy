using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

/// <summary><see cref="LastChanceTestingRule"/>: what the log keeps of an exception no code caught.</summary>
public static class LastChance
{
    /// <summary>How long the unhandled-exception line may take to reach the log before it goes to the standard error.</summary>
    public static readonly TimeSpan WriteWait = TimeSpan.FromSeconds(2);

    private static readonly object InstallGate = new();
    private static readonly LineGate UnobservedLines = new(TimeSpan.FromSeconds(1));
    private static readonly LineGate FallbackLines = new(TimeSpan.FromSeconds(1));
    private static readonly LineGate ErrorFallbackLines = new(TimeSpan.FromSeconds(1));
    private static volatile LastChanceTestingRule _rule = LastChanceTestingRule.None;
    private static bool _installed;
    private static long _unhandled;
    private static long _unobserved;
    private static long _lostLines;

    public static LastChanceTestingRule Rule => _rule;

    public static bool Active => _rule == LastChanceTestingRule.Log;

    /// <summary>Lines <see cref="Warning"/> could not write to the log.</summary>
    public static long LostLines => Interlocked.Read(ref _lostLines);

    /// <summary>Log registers the two handlers once; None removes them, so the process has no handler of its own.</summary>
    public static void Use(LastChanceTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.lastChance has an unknown value ({(int)rule}).");
        lock (InstallGate)
        {
            if (rule == LastChanceTestingRule.Log && !_installed)
            {
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
                _installed = true;
            }
            else if (rule == LastChanceTestingRule.None && _installed)
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
                _installed = false;
            }
            _rule = rule;
        }
    }

    /// <summary>Whether the two handlers are registered now.</summary>
    internal static bool Installed
    {
        get
        {
            lock (InstallGate)
                return _installed;
        }
    }

    /// <summary>The line of a catch block on a timer or a pool item.</summary>
    public static void Warning(string message)
    {
        if (!Active)
        {
            ConsoleLog.Warning(message);
            return;
        }
        try
        {
            ConsoleLog.Warning(message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _lostLines);
            ToStandardError("WARN", $"{message} (the log failed: {exception.GetType().Name}: {exception.Message}; " +
                $"{LostLines} line(s) lost in all)", FallbackLines);
        }
    }

    /// <summary>A line that never throws out, whatever the rule.</summary>
    public static void GuardedLine(bool error, string message)
    {
        try
        {
            if (error)
                ConsoleLog.Error(message);
            else
                ConsoleLog.Warning(message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _lostLines);
            ToStandardError(error ? "FAIL" : "WARN", $"{message} (the log failed: {exception.GetType().Name}: " +
                $"{exception.Message}; {LostLines} line(s) lost in all)", error ? ErrorFallbackLines : FallbackLines);
        }
    }

    internal static void OnUnhandledException(object? sender, UnhandledExceptionEventArgs args)
    {
        if (!Active)
            return;
        Interlocked.Increment(ref _unhandled);
        try
        {
            var thread = Thread.CurrentThread;
            var text = $"Unhandled exception on thread '{thread.Name ?? "unnamed"}' #{thread.ManagedThreadId}" +
                (thread.IsThreadPoolThread ? " (thread pool)" : "") +
                (args.IsTerminating ? "; the process ends" : "") + $": {Describe(args.ExceptionObject)}";
            if (QueuedConsoleSink.OnWriterThread)
            {
                // The queued log's own writer failed.
                ToStandardError("FAIL", text, null);
                return;
            }
            if (!WriteOnFreshThread(text))
                ToStandardError("FAIL", text, null);
            QueuedConsoleSink.Drain();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ToStandardError("FAIL", $"Unhandled exception: {Describe(args.ExceptionObject)} (its line failed: " +
                $"{exception.GetType().Name}: {exception.Message})", null);
        }
    }

    internal static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        if (!Active)
            return;
        var total = Interlocked.Increment(ref _unobserved);
        args.SetObserved();
        if (!UnobservedLines.TryPass(out var hidden))
            return;
        var exceptions = args.Exception.InnerExceptions;
        var first = exceptions.Count > 0 ? exceptions[0] : args.Exception;
        Warning($"Unobserved task exception: {first.GetType().Name}: {first.Message} @ {Where(first)}" +
            (exceptions.Count > 1 ? $" (+{exceptions.Count - 1} more in the same task)" : "") +
            (hidden > 0 ? $"; {hidden} more since the last line" : "") + $"; {total} in all.");
    }

    private static bool WriteOnFreshThread(string text)
    {
        var written = false;
        var writer = new Thread(() =>
        {
            try
            {
                ConsoleLog.Error(text);
                Volatile.Write(ref written, true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Interlocked.Increment(ref _lostLines);
            }
        })
        { IsBackground = true, Name = "last chance log" };
        writer.Start();
        return writer.Join(WriteWait) && Volatile.Read(ref written);
    }

    /// <summary>The last place a line can go.</summary>
    private static void ToStandardError(string level, string text, LineGate? gate)
    {
        var hidden = 0L;
        if (gate is not null && !gate.TryPass(out hidden))
            return;
        try
        {
            Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] [{level}] {text}" +
                (hidden > 0 ? $" ({hidden} more since the last line)" : ""));
            Console.Error.Flush();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _lostLines);
        }
    }

    private static string Describe(object exception) =>
        exception is Exception known ? known.ToString() : $"{exception.GetType().FullName}: {exception}";

    private static string Where(Exception exception) =>
        exception.TargetSite is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "unknown";
}

/// <summary>
/// At most one line per period, lock-free: <see cref="TryPass"/> says whether this one is written and how many were held back since the
/// last one written.
/// </summary>
internal sealed class LineGate(TimeSpan period)
{
    private readonly long _periodMilliseconds = (long)period.TotalMilliseconds;
    private long _next = long.MinValue;
    private long _hidden;

    public bool TryPass(out long hidden)
    {
        var now = Environment.TickCount64;
        var next = Volatile.Read(ref _next);
        if (now >= next && Interlocked.CompareExchange(ref _next, now + _periodMilliseconds, next) == next)
        {
            hidden = Interlocked.Exchange(ref _hidden, 0);
            return true;
        }
        Interlocked.Increment(ref _hidden);
        hidden = 0;
        return false;
    }
}
