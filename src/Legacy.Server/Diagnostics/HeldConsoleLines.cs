namespace Legacy.Server.Diagnostics;

public static class HeldConsoleLines
{
    public const int HoldLimit = 1024;

    /// <summary>A held list that grew past this is let go once written, so a burst does not keep its memory.</summary>
    private const int KeptCapacity = 256;

    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static bool _writing;
    [ThreadStatic] private static List<(string Level, string Message)>? _held;

    internal static Action<bool, string, string>? ObserverHook { get; set; }

    /// <summary>A scope: while it lasts this thread's lines are held (an inactive scope holds nothing).</summary>
    public static Scope Hold(bool active)
    {
        if (!active)
            return default;
        return new Scope(++_depth);
    }

    /// <summary>The hook of <see cref="ConsoleLog"/>: true when the line is held and must not be written now.</summary>
    internal static bool TryHold(string level, string message)
    {
        if (_depth == 0 || _writing)
        {
            ObserverHook?.Invoke(false, level, message);
            return false;
        }
        ObserverHook?.Invoke(true, level, message);
        var held = _held ??= new List<(string Level, string Message)>(32);
        held.Add((level, message));
        if (held.Count >= HoldLimit)
            WriteHeld();
        return true;
    }

    private static void End(int level)
    {
        if (level == 0 || _depth != level)
            return;
        _depth = level - 1;
        if (_depth == 0)
            WriteHeld();
    }

    /// <summary>Every held line through ConsoleLog, in order (ConsoleLog's own level decides the method).</summary>
    private static void WriteHeld()
    {
        var held = _held;
        if (held is null || held.Count == 0)
            return;
        _writing = true;
        try
        {
            foreach (var (level, message) in held)
                switch (level)
                {
                    case " OK ":
                        ConsoleLog.Success(message);
                        break;
                    case "WARN":
                        ConsoleLog.Warning(message);
                        break;
                    case "FAIL":
                        ConsoleLog.Error(message);
                        break;
                    default:
                        ConsoleLog.Info(message);
                        break;
                }
        }
        finally
        {
            _writing = false;
            held.Clear();
            if (held.Capacity > KeptCapacity)
                _held = null;
        }
    }

    /// <summary>One hold; <see cref="Dispose"/> ends it (again is a no-op).</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly int _level;

        internal Scope(int level) => _level = level;

        public void Dispose() => End(_level);
    }
}
