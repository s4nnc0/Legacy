namespace Legacy.Server.Diagnostics;

/// <summary>The summaries written at the process exit: each rule that keeps a window of counts registers its flush once.</summary>
public static class ExitSummaries
{
    /// <summary>Flushes held at most (each is a static rule, registered once).</summary>
    internal const int Capacity = 16;

    private static readonly object Gate = new();
    private static readonly List<(string Name, Action Flush)> Flushes = new(Capacity);
    private static int _hooked;
    private static long _failures;

    /// <summary>Flushes or drains that failed at an exit (the line goes to standard error).</summary>
    internal static long Failures => Interlocked.Read(ref _failures);

    internal static string[] Names
    {
        get
        {
            lock (Gate)
                return [.. Flushes.Select(entry => entry.Name)];
        }
    }

    public static void Register(string name, Action flush)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(flush);
        lock (Gate)
        {
            if (Flushes.Any(entry => entry.Name == name))
                return;
            if (Flushes.Count >= Capacity)
                throw new InvalidOperationException($"Exit summaries hold at most {Capacity} flushes; {name} is one too many.");
            Flushes.Add((name, flush));
        }
        if (Interlocked.Exchange(ref _hooked, 1) == 0)
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => Run();
    }

    private static void Run()
    {
        (string Name, Action Flush)[] flushes;
        lock (Gate)
            flushes = [.. Flushes];
        RunAll(flushes, QueuedConsoleSink.Drain);
    }

    /// <summary>
    /// Every flush in its order, then <paramref name="drain"/> once; a failure is one line on standard error and does not stop the rest.
    /// </summary>
    internal static int RunAll(IReadOnlyList<(string Name, Action Flush)> flushes, Action drain)
    {
        var failed = 0;
        foreach (var (name, flush) in flushes)
        {
            try
            {
                flush();
            }
            catch (Exception exception)
            {
                failed++;
                WriteError($"{name} summary not written at exit: {exception.GetType().Name}: {exception.Message}");
            }
        }
        try
        {
            drain();
        }
        catch (Exception exception)
        {
            failed++;
            WriteError($"log sink not drained at exit: {exception.GetType().Name}: {exception.Message}");
        }
        if (failed > 0)
            Interlocked.Add(ref _failures, failed);
        return failed;
    }

    private static void WriteError(string line)
    {
        try
        {
            Console.Error.WriteLine(line);
        }
        catch (Exception)
        {
            // Standard error failed as well while the process ends: nothing is left to write the line to.
        }
    }
}
