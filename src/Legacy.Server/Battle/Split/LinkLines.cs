using System.Net.Sockets;
using System.Text.Json;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The lines of the link.</summary>
internal static class LinkLines
{
    public static string Describe(Exception exception) => exception switch
    {
        JsonException json => $"JsonException at {json.Path ?? "$"}",
        SocketException socket => $"SocketException {socket.SocketErrorCode}",
        IOException { InnerException: SocketException socket } => $"IOException ({socket.SocketErrorCode})",
        LinkFrameException frame => $"frame: {frame.Reason}",
        _ => exception.TargetSite is { } site
            ? $"{exception.GetType().Name} in {site.DeclaringType?.Name}.{site.Name}"
            : exception.GetType().Name,
    };

    public static string Frame(LinkType type, ulong seq, int length, string? key = null) =>
        key is null ? $"{Name(type)} #{seq} ({length} B)" : $"{Name(type)} #{seq} ({length} B, {key})";

    public static string Name(LinkType type) =>
        Enum.IsDefined(type) ? type.ToString() : $"type 0x{(byte)type:X2}";
}

/// <summary>One budget per kind of line: at most one line per period, the rest counted on the next one.</summary>
internal sealed class LinkLineBudgets(TimeSpan period)
{
    private readonly FaultLineBudget?[] _byType = new FaultLineBudget?[256];
    private readonly Dictionary<string, FaultLineBudget> _byName = new(StringComparer.Ordinal);

    public FaultLineBudget For(LinkType type)
    {
        var index = (byte)type;
        var budget = Volatile.Read(ref _byType[index]);
        if (budget is not null)
            return budget;
        var made = new FaultLineBudget(1, period);
        return Interlocked.CompareExchange(ref _byType[index], made, null) ?? made;
    }

    public FaultLineBudget For(string name)
    {
        lock (_byName)
        {
            if (!_byName.TryGetValue(name, out var budget))
                _byName[name] = budget = new FaultLineBudget(1, period);
            return budget;
        }
    }

    public void Warn(string name, string line)
    {
        if (For(name).Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }

    public void Error(string name, string line)
    {
        if (For(name).Admit(line) is { } admitted)
            ConsoleLog.Error(admitted);
    }
}
