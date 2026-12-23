using System.Text;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The client's 7F:01 on the Battle channel.</summary>
public static class BattleCrashReport
{
    public const int ChunksLogged = 4;
    private const int LineLength = 300;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> Chunks = new();

    public static void Log(long connectionId, ReadOnlySpan<byte> report)
    {
        if (report.Length == 0 || Chunks.AddOrUpdate(connectionId, 1, (_, count) => count + 1) > ChunksLogged)
            return;
        if (Chunks.Count > 4096)
            Chunks.Clear();
        var kind = report[0];
        var text = Encoding.UTF8.GetString(report[1..]).TrimEnd('\0');
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = lines.Length == 0 ? "<empty>" : Bound(lines[0]);
        var fault = lines.FirstOrDefault(line => line.Contains("Eip=0x", StringComparison.OrdinalIgnoreCase)) is { } found
            ? Bound(found) : "<not in this chunk>";
        ConsoleLog.Warning($"Battle[{connectionId}] {(kind == 3 ? "client crash report" : "client diagnostic report")} " +
            $"(Kind: 0x{kind:X2}, Bytes: {report.Length}, Summary: {summary}, FaultContext: {fault}).");
    }

    private static string Bound(string line) => line.Length <= LineLength ? line : line[..LineLength] + "…";
}
