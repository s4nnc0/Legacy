using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

public static class ConnectionLimits
{
    /// <summary>At most one refusal line per port in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>How often the refusals of the period are written as one line, when there are any.</summary>
    public static readonly TimeSpan SummaryPeriod = TimeSpan.FromSeconds(60);

    private static readonly ConcurrentDictionary<int, PortPlaces> Ports = new();
    private static readonly object TimerGate = new();
    private static readonly object OddityGate = new();
    private static volatile ConnectionLimitsTestingRule _rule = ConnectionLimitsTestingRule.None;
    private static volatile ConnectionLimitOptions _values = new();
    private static ITimer? _summaryTimer;
    private static long _refused;
    private static long _refusedByAddress;
    private static long _refusedByTotal;
    private static long _entered;
    private static long _summaryFailures;
    private static long _unreadable;
    private static long _resetFailures;
    private static long _windowUnreadable;
    private static long _windowResetFailures;
    private static long _lastOddity = long.MinValue / 2;
    private static long _hiddenOddities;

    public static ConnectionLimitsTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets PerAddress).</summary>
    public static ConnectionLimitOptions Values => _values;

    /// <summary>The first test of the hook in <see cref="TcpService"/>: false under None.</summary>
    public static bool Active => _rule == ConnectionLimitsTestingRule.PerAddress;

    /// <summary>Connections reset above a limit since the start, every port together.</summary>
    public static long Refused => Interlocked.Read(ref _refused);

    /// <summary>Connections given a place since the start.</summary>
    public static long Entered => Interlocked.Read(ref _entered);

    /// <summary>Connections whose peer address could not be read (counted under <see cref="AddressKey.Unknown"/>).</summary>
    public static long Unreadable => Interlocked.Read(ref _unreadable);

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action<Socket> Reset { get; set; } = static socket => socket.Close(0);

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>Connections holding a place on the port now.</summary>
    public static int Open(int port)
    {
        if (!Ports.TryGetValue(port, out var places))
            return 0;
        lock (places.Gate)
            return places.Open;
    }

    /// <summary>
    /// The rule and numbers of every connection accepted afterwards; a number outside the enum, and under PerAddress a limit below 1, is
    /// refused.
    /// </summary>
    public static void Use(ConnectionLimitsTestingRule rule, ConnectionLimitOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.connectionLimits must be none or perAddress; the configuration gives {rule:D}.");
        values ??= new ConnectionLimitOptions();
        if (rule == ConnectionLimitsTestingRule.PerAddress && (values.PerAddress < 1 || values.Total < 1))
            throw new InvalidDataException("testing.connectionLimitValues needs perAddress and total of 1 or more; the configuration gives " +
                $"perAddress {values.PerAddress}, total {values.Total}.");
        lock (TimerGate)
        {
            _values = values;
            _rule = rule;
            if (rule == ConnectionLimitsTestingRule.PerAddress)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, SummaryPeriod, SummaryPeriod);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
    }

    /// <summary>
    /// The hook of <see cref="TcpService"/>: a place for the connection, released when the returned object is disposed, or null when the
    /// connection is above a limit.
    /// </summary>
    public static IDisposable? Enter(string service, IPEndPoint endpoint, long clientId, TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(client);
        var remote = RemoteOf(service, clientId, client);
        var place = Enter(service, endpoint.Port, AddressKey.Of(remote), out var refusal);
        if (place is not null)
            return place;
        try
        {
            // An abortive close: the peer gets a reset and the server keeps no TIME_WAIT.
            Reset(client.Client);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // TcpService's dispose of the connection follows either way and closes it.
            var failed = Interlocked.Increment(ref _resetFailures);
            Interlocked.Increment(ref _windowResetFailures);
            WriteOddity($"{service}[{clientId}] above its limit could not be reset ({exception.GetType().Name}: {exception.Message}); " +
                $"its dispose closes it (connectionLimits; {failed} since the start");
        }
        if (refusal is { } line)
            LastChance.GuardedLine(error: false, $"{service}[{clientId}] {line}");
        return null;
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        return $"Connection limits: {rule} (" + (rule == ConnectionLimitsTestingRule.PerAddress
            ? $"at most {values.PerAddress} connections at once from one address (an IPv6 address by its /64) and " +
              $"{values.Total} in all on each port; one above either is reset before its line, key agreement and hello, " +
              $"the others go on; one line a second at most per port, a summary every {SummaryPeriod.TotalSeconds:0} s"
            : "no limit: every accepted connection gets its line, key agreement and hello") + ").";
    }

    internal static IDisposable? Enter(string service, int port, AddressKey address, out string? refusal)
    {
        var values = _values;
        var places = Ports.GetOrAdd(port, static (number, name) => new PortPlaces(number, name), service);
        bool byTotal;
        int fromAddress, open;
        long hidden;
        lock (places.Gate)
        {
            places.ByAddress.TryGetValue(address, out fromAddress);
            open = places.Open;
            if (fromAddress < values.PerAddress && open < values.Total)
            {
                places.ByAddress[address] = fromAddress + 1;
                places.Open = open + 1;
                Interlocked.Increment(ref _entered);
                refusal = null;
                return new Place(places, address);
            }
            byTotal = fromAddress < values.PerAddress;
            if (byTotal)
                places.WindowByTotal++;
            else
                places.WindowByAddress++;
            var now = Clock();
            if (now - places.LastLine < (long)LinePeriod.TotalMilliseconds)
            {
                places.Hidden++;
                hidden = -1;
            }
            else
            {
                places.LastLine = now;
                hidden = places.Hidden;
                places.Hidden = 0;
            }
        }
        var refused = Interlocked.Increment(ref _refused);
        if (byTotal)
            Interlocked.Increment(ref _refusedByTotal);
        else
            Interlocked.Increment(ref _refusedByAddress);
        if (hidden < 0)
        {
            refusal = null;
            return null;
        }
        refusal = (byTotal
                ? $"refused a connection from {address}: {open} open on port {port} (limit {values.Total})"
                : $"refused a connection from {address}: {fromAddress} open from that address on port {port} (limit {values.PerAddress})") +
            $" (connectionLimits; {refused} refused since the start" + (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").";
        return null;
    }

    /// <summary>The refusals of the period, as one line per call when there are any (the summary timer's work).</summary>
    internal static void Summarize()
    {
        var parts = new List<string>();
        long inWindow = 0;
        foreach (var places in Ports.Values.OrderBy(places => places.Port))
        {
            long byAddress, byTotal;
            lock (places.Gate)
            {
                byAddress = places.WindowByAddress;
                byTotal = places.WindowByTotal;
                places.WindowByAddress = 0;
                places.WindowByTotal = 0;
            }
            if (byAddress + byTotal == 0)
                continue;
            inWindow += byAddress + byTotal;
            parts.Add($"{places.Service} port {places.Port}: {byAddress} over the address limit, {byTotal} over the port limit");
        }
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        var unreadable = Interlocked.Exchange(ref _windowUnreadable, 0);
        var resetFailures = Interlocked.Exchange(ref _windowResetFailures, 0);
        if (inWindow == 0 && unreadable == 0 && resetFailures == 0 && failures == 0)
            return;
        LastChance.GuardedLine(error: false, $"Connection limits: {inWindow} connections refused in the last {SummaryPeriod.TotalSeconds:0} s" +
            (parts.Count > 0 ? $" ({string.Join("; ", parts)})" : "") + $"; {Refused} since the start" +
            (unreadable > 0 ? $"; {unreadable} peer addresses unreadable" : "") +
            (resetFailures > 0 ? $"; {resetFailures} resets failed" : "") + " (connectionLimits" +
            (failures > 0 ? $"; {failures} summaries not written" : "") + ").");
    }

    /// <summary>A line about a connection the count could not read or reset: one a second at most, the rest counted.</summary>
    private static void WriteOddity(string text)
    {
        var now = Clock();
        long hidden;
        lock (OddityGate)
        {
            if (now - _lastOddity < (long)LinePeriod.TotalMilliseconds)
            {
                _hiddenOddities++;
                return;
            }
            _lastOddity = now;
            hidden = _hiddenOddities;
            _hiddenOddities = 0;
        }
        LastChance.GuardedLine(error: false, text + (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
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
            LastChance.GuardedLine(error: false, $"Connection limits summary failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static IPEndPoint? RemoteOf(string service, long clientId, TcpClient client)
    {
        try
        {
            return client.Client.RemoteEndPoint as IPEndPoint;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // A peer gone between the accept and here: the connection counts under the unknown address.
            var unreadable = Interlocked.Increment(ref _unreadable);
            Interlocked.Increment(ref _windowUnreadable);
            WriteOddity($"{service}[{clientId}] peer address could not be read ({exception.GetType().Name}: {exception.Message}); " +
                $"it counts under an unknown address (connectionLimits; {unreadable} since the start");
            return null;
        }
    }

    private sealed class PortPlaces(int port, string service)
    {
        public readonly object Gate = new();
        public readonly Dictionary<AddressKey, int> ByAddress = new();
        public int Port { get; } = port;
        public string Service { get; } = service;
        public int Open;
        public long LastLine = long.MinValue / 2;
        public long Hidden;
        public long WindowByAddress;
        public long WindowByTotal;
    }

    /// <summary>One connection's place; the first dispose gives it back, a second does nothing.</summary>
    private sealed class Place(PortPlaces places, AddressKey address) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;
            lock (places.Gate)
            {
                if (places.ByAddress.TryGetValue(address, out var count) && count > 1)
                    places.ByAddress[address] = count - 1;
                else
                    places.ByAddress.Remove(address);
                places.Open--;
            }
        }
    }
}

/// <summary>The address a limit counts by.</summary>
public readonly record struct AddressKey(byte Family, ulong Bits)
{
    public static AddressKey Unknown { get; } = new(0, 0);

    public static AddressKey Of(IPEndPoint? endpoint) => Of(endpoint?.Address);

    public static AddressKey Of(IPAddress? address)
    {
        if (address is null)
            return Unknown;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out var written))
            return Unknown;
        return written switch
        {
            4 => new AddressKey(4, BinaryPrimitives.ReadUInt32BigEndian(bytes)),
            16 => new AddressKey(6, BinaryPrimitives.ReadUInt64BigEndian(bytes)),
            _ => Unknown,
        };
    }

    public override string ToString()
    {
        switch (Family)
        {
            case 4:
            {
                Span<byte> bytes = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)Bits);
                return new IPAddress(bytes).ToString();
            }
            case 6:
            {
                Span<byte> bytes = stackalloc byte[16];
                BinaryPrimitives.WriteUInt64BigEndian(bytes, Bits);
                return new IPAddress(bytes).ToString() + "/64";
            }
            default:
                return "an unknown address";
        }
    }
}
