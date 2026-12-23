namespace Legacy.Server.Diagnostics;

/// <summary>One edit <see cref="ConsoleLog"/> makes to each line it writes while it is set.</summary>
public static class ConsoleLineEdit
{
    public static Func<string, string>? Edit { get; set; }
}
