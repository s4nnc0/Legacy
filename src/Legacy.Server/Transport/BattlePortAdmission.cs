using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

/// <summary><see cref="BattlePortAdmissionTestingRule"/>: which addresses the Battle process's public Battle port serves.</summary>
public static class BattlePortAdmission
{
    /// <summary>The addresses kept at most.</summary>
    public const int Capacity = 16_384;

    /// <summary>At most one WARN line in this period; the others are counted on the next line.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    private static readonly ConcurrentDictionary<IPAddress, long> Entries = new();
    private static volatile BattlePortAdmissionTestingRule _rule = BattlePortAdmissionTestingRule.Open;
    private static int _guardedPort;
    private static long _closed;
    private static long _notKept;
    private static int _count;
    private static LineGate _closedLines = new(LinePeriod);
    private static LineGate _fullLines = new(LinePeriod);

    public static BattlePortAdmissionTestingRule Rule => _rule;

    /// <summary>Whether the guarded port is filtered (LeasedAddresses): only then are entries kept.</summary>
    public static bool Filters => _rule == BattlePortAdmissionTestingRule.LeasedAddresses;

    /// <summary>Connections closed at the accept, every one since the start.</summary>
    public static long Closed => Interlocked.Read(ref _closed);

    /// <summary>The port filtered (the Battle process's public port); 0 in the town.</summary>
    public static int GuardedPort => Volatile.Read(ref _guardedPort);

    /// <summary>The addresses kept now (ended ones included until a purge).</summary>
    internal static int Count => Volatile.Read(ref _count);

    public static void Use(BattlePortAdmissionTestingRule rule, AcceptErrorsTestingRule acceptErrors, BattleProcessTestingRule battleProcess,
        BattleProcessPveTestingRule battleProcessPve = BattleProcessPveTestingRule.InProcess)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battlePortAdmission must be open or leasedAddresses; the configuration gives {rule:D}.");
        if (rule == BattlePortAdmissionTestingRule.LeasedAddresses && battleProcess != BattleProcessTestingRule.Separate)
            throw new InvalidDataException("testing.battlePortAdmission leasedAddresses filters the Battle process's public port and needs " +
                $"testing.battleProcess separate (the town's own Battle port is never filtered); the configuration gives {battleProcess}.");
        if (rule == BattlePortAdmissionTestingRule.LeasedAddresses && acceptErrors != AcceptErrorsTestingRule.Continue)
            throw new InvalidDataException("testing.battlePortAdmission leasedAddresses needs testing.acceptErrors continue (the address is " +
                $"checked in that accept loop, before the key exchange); the configuration gives {acceptErrors}.");
        // Only a match's CreateMatch keeps its seats' addresses.
        if (rule == BattlePortAdmissionTestingRule.LeasedAddresses && battleProcessPve == BattleProcessPveTestingRule.Separate)
            throw new InvalidDataException("testing.battlePortAdmission leasedAddresses keeps the addresses of the matches only and cannot run " +
                "with testing.battleProcessPve separate (the Campaign battles placed in the Battle process keep none, so their players " +
                "would be closed at its public port); the configuration gives separate.");
        _rule = rule;
        if (rule == BattlePortAdmissionTestingRule.Open && !Entries.IsEmpty)
            Clear();
    }

    /// <summary>The start line of the rule.</summary>
    public static string StartLine() => _rule == BattlePortAdmissionTestingRule.LeasedAddresses
        ? "Battle port admission: LeasedAddresses (on the Battle process's public port only an address that holds a live lease of a " +
          "match created there gets the key exchange and the hello; any other connection is closed at the accept, counted, one line " +
          $"a second at most; at most {Capacity} addresses kept; the town's Battle port is never filtered)."
        : "Battle port admission: Open (every address gets the key exchange and the hello on the Battle port).";

    /// <summary>The port the rule filters: the Battle process's public port (set by the Battle process only).</summary>
    internal static void Guard(int port) => Volatile.Write(ref _guardedPort, port);

    public static bool Allow(string? address, long untilTick)
    {
        if (!Filters || string.IsNullOrWhiteSpace(address) || !IPAddress.TryParse(address, out var parsed))
            return false;
        var now = Environment.TickCount64;
        if (untilTick <= now)
            return false;
        var key = parsed.MapToIPv6();
        if (!Entries.ContainsKey(key) && Count >= Capacity)
        {
            Purge(now);
            if (Count >= Capacity)
            {
                Interlocked.Increment(ref _notKept);
                if (_fullLines.TryPass(out var hidden))
                    LastChance.GuardedLine(error: false, $"Battle port admission: {Capacity} live addresses are kept already; a lease's " +
                        "address is not kept, so that client is closed at the Battle port" + (hidden > 0 ? $" ({hidden} more not shown)" : "") + ".");
                return false;
            }
        }
        // The factory that ran last says whether the address was added (a lost add runs the update after it).
        var added = false;
        Entries.AddOrUpdate(key, _ => { added = true; return untilTick; }, (_, kept) => { added = false; return Math.Max(kept, untilTick); });
        if (added)
            Interlocked.Increment(ref _count);
        return true;
    }

    /// <summary>Whether <paramref name="remote"/> holds a live entry (always under Open).</summary>
    public static bool Admits(IPAddress remote)
    {
        ArgumentNullException.ThrowIfNull(remote);
        if (!Filters)
            return true;
        var key = remote.MapToIPv6();
        if (!Entries.TryGetValue(key, out var until))
            return false;
        if (until > Environment.TickCount64)
            return true;
        Remove(new KeyValuePair<IPAddress, long>(key, until));
        return false;
    }

    /// <summary>In the accept loop, before the connection is handed on.</summary>
    internal static bool Closes(TcpListener listener, TcpClient client)
    {
        if (!Filters)
            return false;
        var port = GuardedPort;
        if (port == 0 || listener.LocalEndpoint is not IPEndPoint local || local.Port != port)
            return false;
        IPAddress? remote = null;
        try
        {
            remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        if (remote is not null && Admits(remote))
            return false;
        Interlocked.Increment(ref _closed);
        try
        {
            client.Dispose();
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        if (_closedLines.TryPass(out var hidden))
            LastChance.GuardedLine(error: false, $"Battle port {port}: {remote?.ToString() ?? "an unreadable address"} holds no live lease of a " +
                "match created here; closed before the key exchange" + (hidden > 0 ? $" ({hidden} more not shown)" : "") + ".");
        return true;
    }

    private static void Purge(long now)
    {
        foreach (var entry in Entries)
            if (entry.Value <= now)
                Remove(entry);
    }

    private static void Remove(KeyValuePair<IPAddress, long> entry)
    {
        if (Entries.TryRemove(entry))
            Interlocked.Decrement(ref _count);
    }

    private static void Clear()
    {
        Entries.Clear();
        Volatile.Write(ref _count, 0);
    }
}
