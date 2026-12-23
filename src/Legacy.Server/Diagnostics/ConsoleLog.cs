namespace Legacy.Server.Diagnostics;

public static class ConsoleLog
{
    private static readonly object Sync = new();

    public static void Info(string message) => Write("INFO", ConsoleColor.Gray, message);
    public static void Success(string message) => Write(" OK ", ConsoleColor.Green, message);
    public static void Warning(string message) => Write("WARN", ConsoleColor.Yellow, message);
    public static void Error(string message) => Write("FAIL", ConsoleColor.Red, message);

    private static void Write(string level, ConsoleColor color, string message)
    {
        if (ConsoleLineEdit.Edit is { } edit) message = edit(message);
        if (HeldConsoleLines.TryHold(level, message)) return;
        // testing.logLineBudget, then testing.logEscape: a line held is counted and escaped once, when it is written; off: as given.
        if (LogLineBudget.Active && LogLineBudget.Suppresses(level, ref message)) return;
        if (LogEscape.Active) message = LogEscape.Apply(message);
        lock (Sync)
        {
            var previous = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write($"[{DateTimeOffset.Now:HH:mm:ss}] ");
            Console.ForegroundColor = color;
            Console.Write($"[{level}] ");
            Console.ForegroundColor = previous;
            Console.WriteLine(message);
        }
    }
}
