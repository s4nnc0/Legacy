using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.Transport;

namespace Legacy.Server.Login;

/// <summary>
/// <see cref="LoginLimitsTestingRule"/>: under PerAddress, the Login read loop hands every account login 01:01 here before its own call.
/// </summary>
public static class LoginLimits
{
    /// <summary>The 01:01 result whose message (0x100112) asks the player to wait and try again.</summary>
    public const int NotResponding = LoginStoragePolicy.NotResponding;

    /// <summary>Keys each table holds at most.</summary>
    public const int TableLimit = 16_384;

    /// <summary>The one key of every account name with a non-ASCII character other than U+0130 and U+212A.</summary>
    internal const string OtherNames = "\u0000other";

    /// <summary>At most one refusal line in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>How often the refusals of the period are written as one line, and the tables swept.</summary>
    public static readonly TimeSpan SummaryPeriod = TimeSpan.FromSeconds(60);

    private static readonly object Gate = new();
    private static readonly object LineGate = new();
    private static readonly object TimerGate = new();
    private static readonly Dictionary<AddressKey, Bucket> ByAddress = new();
    private static readonly Dictionary<NameAtAddress, Bucket> ByPair = new();
    private static readonly Dictionary<string, Bucket> ByName = new(StringComparer.Ordinal);
    private static readonly Dictionary<NameAtAddress, long> Known = new();
    private static volatile LoginLimitsTestingRule _rule = LoginLimitsTestingRule.None;
    private static volatile LoginLimitOptions _values = new();
    private static ITimer? _summaryTimer;
    private static long _lastSweep = long.MinValue / 2;
    private static long _lastLine = long.MinValue / 2;
    private static long _hidden;
    private static long _windowByAddress;
    private static long _windowByName;
    private static long _windowByNameTotal;
    private static long _windowUntracked;
    private static long _windowForgotten;
    private static long _windowUnreadable;
    private static long _calls;
    private static long _refused;
    private static long _refusedByAddress;
    private static long _refusedByName;
    private static long _refusedByNameTotal;
    private static long _untracked;
    private static long _floored;
    private static long _unreadable;
    private static long _summaryFailures;

    public static LoginLimitsTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets PerAddress).</summary>
    public static LoginLimitOptions Values => _values;

    /// <summary>The first test of the hook in the Login read loop: false under None.</summary>
    public static bool Active => _rule == LoginLimitsTestingRule.PerAddress;

    /// <summary>01:01 requests answered -30105 here since the start.</summary>
    public static long Refused => Interlocked.Read(ref _refused);

    /// <summary>01:01 requests a full table left unlimited by its address or name (one per table).</summary>
    public static long Untracked => Interlocked.Read(ref _untracked);

    /// <summary>01:01 requests whose connection's peer address could not be read (counted under the unknown address).</summary>
    public static long Unreadable => Interlocked.Read(ref _unreadable);

    internal static Func<long> Clock { get; set; } = static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    internal static Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = static (wait, token) => Task.Delay(wait, token);

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    internal static int? TableLimitHook { get; set; }

    /// <summary>
    /// The rule and numbers of every 01:01 afterwards; a number outside the enum, and under PerAddress a number out of range, is refused;
    /// null numbers are the defaults.
    /// </summary>
    public static void Use(LoginLimitsTestingRule rule, LoginLimitOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loginLimits must be none or perAddress; the configuration gives {rule:D}.");
        values ??= new LoginLimitOptions();
        if (rule == LoginLimitsTestingRule.PerAddress &&
            (values.AddressBurst < 1 || values.AddressPerMinute < 1 || values.NameBurst < 1 || values.NamePerMinute < 1 ||
             values.NameTotalBurst < 1 || values.NameTotalPerMinute < 1 || values.RejectFloorMs is < 0 or > 10_000))
            throw new InvalidDataException("testing.loginLimitValues needs addressBurst, addressPerMinute, nameBurst, namePerMinute, " +
                "nameTotalBurst and nameTotalPerMinute of 1 or more and rejectFloorMs from 0 to 10000; the configuration gives " +
                $"{values.AddressBurst}, {values.AddressPerMinute}, {values.NameBurst}, {values.NamePerMinute}, {values.NameTotalBurst}, " +
                $"{values.NameTotalPerMinute} and {values.RejectFloorMs}.");
        lock (TimerGate)
        {
            _values = values;
            _rule = rule;
            if (rule == LoginLimitsTestingRule.PerAddress)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, SummaryPeriod, SummaryPeriod);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        return $"Login limits: {rule} (" + (rule == LoginLimitsTestingRule.PerAddress
            ? $"01:01 takes a token of its address ({values.AddressBurst} at once, {values.AddressPerMinute} a minute), of its account " +
              $"name at that address ({values.NameBurst} at once, {values.NamePerMinute} a minute) and, unless the name logged in from " +
              $"that address before, of its account name over every address ({values.NameTotalBurst} at once, {values.NameTotalPerMinute} " +
              $"a minute); a login gives its name tokens back; one with none is answered {NotResponding} (\"the server is not " +
              "responding, try again\") without the storage read and the password check, gives its tokens back, its connection " +
              $"open; every 01:01 answered with anything but a login leaves {values.RejectFloorMs} ms after it came at the earliest, " +
              "an unknown name and a wrong password alike"
            : "every 01:01 is checked; an unknown name is answered without the password check, sooner than a wrong password") + ").";
    }

    /// <summary>The read loop hands only the account login here.</summary>
    public static bool Takes(ushort opcode) => opcode == (ushort)LoginOpcode.AccountLogin;

    /// <summary>The Login read loop's call for 01:01 under PerAddress, with the connection the request came on.</summary>
    public static Task<byte[]> ProcessAsync(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        return ProcessAsync(processor, session, packet, AddressKey.Of(RemoteOf(session.ConnectionId, client)), cancellationToken);
    }

    /// <summary>The limit, then the read loop's own way.</summary>
    internal static async Task<byte[]> ProcessAsync(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        AddressKey address,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(packet);
        var came = Clock();
        Interlocked.Increment(ref _calls);
        if (packet.Length < 6)
            return await Chain(processor, session, packet, cancellationToken);
        var values = _values;
        var name = NameOf(packet) is { } read ? NameKey(read) : null;
        var verdict = Take(address, name, values, came, out var spent);
        if (verdict != Verdict.Checked)
        {
            var refusal = Refusal(session, packet);
            WriteRefusal(session.ConnectionId, address, verdict, values);
            await HoldToFloorAsync(came, values, cancellationToken);
            return refusal;
        }
        var answer = await Chain(processor, session, packet, cancellationToken);
        if (IsLogin(answer))
        {
            if (name is not null)
                Succeeded(name, address, spent, values);
        }
        else
        {
            await HoldToFloorAsync(came, values, cancellationToken);
        }
        return answer;
    }

    /// <summary>The Login read loop's own way for 01:01, in its order (LoginService).</summary>
    internal static Task<byte[]> Chain(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        CancellationToken cancellationToken)
    {
        const ushort opcode = (ushort)LoginOpcode.AccountLogin;
        if (LoginStoragePolicy.Refuse && LoginStoragePolicy.Takes(opcode))
            return LoginStoragePolicy.ProcessAsync(processor, session, packet, cancellationToken);
        if (AccountLoginWorkers.Takes(opcode))
            return AccountLoginWorkers.ProcessAsync(processor, session, packet, cancellationToken);
        return Task.FromResult(processor.Process(session, packet));
    }

    internal static string NameKey(string name)
    {
        Span<char> key = name.Length <= 256 ? stackalloc char[name.Length] : new char[name.Length];
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (character is >= 'A' and <= 'Z')
                key[index] = (char)(character | 0x20);
            else if (character < 0x80)
                key[index] = character;
            else if (character == 'İ')
                key[index] = 'i';
            else if (character == 'K')
                key[index] = 'k';
            else
                return OtherNames;
        }
        return new string(key);
    }

    /// <summary>The refusals of the period as one line when there are any; the tables swept of full buckets.</summary>
    internal static void Summarize()
    {
        var values = _values;
        var now = Clock();
        long byAddress, byName, byNameTotal, untracked, forgotten;
        int addresses, pairs, names, known;
        lock (Gate)
        {
            Sweep(now, values);
            byAddress = _windowByAddress;
            byName = _windowByName;
            byNameTotal = _windowByNameTotal;
            untracked = _windowUntracked;
            forgotten = _windowForgotten;
            _windowByAddress = _windowByName = _windowByNameTotal = _windowUntracked = _windowForgotten = 0;
            addresses = ByAddress.Count;
            pairs = ByPair.Count;
            names = ByName.Count;
            known = Known.Count;
        }
        var unreadable = Interlocked.Exchange(ref _windowUnreadable, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (byAddress + byName + byNameTotal + untracked + forgotten + unreadable == 0 && failures == 0)
            return;
        LastChance.GuardedLine(error: false, $"Login limits: {byAddress + byName + byNameTotal} account logins refused in the last " +
            $"{SummaryPeriod.TotalSeconds:0} s ({byAddress} by address, {byName} by account name at one address, {byNameTotal} by " +
            "account name over every address)" +
            (untracked > 0 ? $", {untracked} left unlimited by a full table" : "") +
            (unreadable > 0 ? $", {unreadable} from an unreadable peer address" : "") +
            (forgotten > 0 ? $", {forgotten} known names dropped for room" : "") +
            $"; {Refused} since the start; tables hold {addresses} addresses, {pairs} names at an address, {names} names and " +
            $"{known} known names at an address (loginLimits" + (failures > 0 ? $"; {failures} summaries not written" : "") + ").");
    }

    private enum Verdict
    {
        Checked,
        ByAddress,
        ByName,
        ByNameTotal,
    }

    [Flags]
    private enum Spent
    {
        None = 0,
        Pair = 1,
        Name = 2,
    }

    /// <summary>An account name (its <see cref="NameKey"/>) at one address.</summary>
    private readonly record struct NameAtAddress(string Name, AddressKey Address);

    private static Verdict Take(AddressKey address, string? name, LoginLimitOptions values, long now, out Spent spent)
    {
        var untracked = 0;
        Verdict verdict;
        lock (Gate)
        {
            verdict = TakeLocked(address, name, values, now, ref untracked, out spent);
            switch (verdict)
            {
                case Verdict.ByAddress:
                    _windowByAddress++;
                    break;
                case Verdict.ByName:
                    _windowByName++;
                    break;
                case Verdict.ByNameTotal:
                    _windowByNameTotal++;
                    break;
            }
            _windowUntracked += untracked;
        }
        if (untracked > 0)
        {
            Interlocked.Add(ref _untracked, untracked);
            WriteUntracked();
        }
        return verdict;
    }

    /// <summary>The tokens of one 01:01; a refusal gives back the ones it took.</summary>
    private static Verdict TakeLocked(AddressKey address, string? name, LoginLimitOptions values, long now, ref int untracked, out Spent spent)
    {
        spent = Spent.None;
        var forAddress = Find(ByAddress, address, values.AddressBurst, now, values);
        if (forAddress is null)
            untracked++;
        else if (!forAddress.TryTake(now, values.AddressBurst, values.AddressPerMinute))
            return Verdict.ByAddress;
        if (name is null)
            return Verdict.Checked;
        var pair = new NameAtAddress(name, address);
        var forPair = Find(ByPair, pair, values.NameBurst, now, values);
        if (forPair is null)
            untracked++;
        else if (!forPair.TryTake(now, values.NameBurst, values.NamePerMinute))
        {
            forAddress?.Give(now, values.AddressBurst, values.AddressPerMinute);
            return Verdict.ByName;
        }
        if (forPair is not null)
            spent |= Spent.Pair;
        // The address the name logged in from before keeps its way in, whatever the other addresses spent.
        if (Known.ContainsKey(pair))
            return Verdict.Checked;
        var forName = Find(ByName, name, values.NameTotalBurst, now, values);
        if (forName is null)
            untracked++;
        else if (!forName.TryTake(now, values.NameTotalBurst, values.NameTotalPerMinute))
        {
            forPair?.Give(now, values.NameBurst, values.NamePerMinute);
            forAddress?.Give(now, values.AddressBurst, values.AddressPerMinute);
            spent = Spent.None;
            return Verdict.ByNameTotal;
        }
        if (forName is not null)
            spent |= Spent.Name;
        return Verdict.Checked;
    }

    /// <summary>The key's bucket, a new full one, or null when the table is full even after a sweep.</summary>
    private static Bucket? Find<TKey>(Dictionary<TKey, Bucket> table, TKey key, int burst, long now, LoginLimitOptions values)
        where TKey : notnull
    {
        if (table.TryGetValue(key, out var bucket))
            return bucket;
        var limit = TableLimitHook ?? TableLimit;
        if (table.Count >= limit && now - _lastSweep >= (long)LinePeriod.TotalMilliseconds)
            Sweep(now, values);
        if (table.Count >= limit)
            return null;
        bucket = new Bucket(burst, now);
        table[key] = bucket;
        return bucket;
    }

    /// <summary>Drops every bucket that would be full now (the same as no bucket).</summary>
    private static void Sweep(long now, LoginLimitOptions values)
    {
        _lastSweep = now;
        Drop(ByAddress, now, values.AddressBurst, values.AddressPerMinute);
        Drop(ByPair, now, values.NameBurst, values.NamePerMinute);
        Drop(ByName, now, values.NameTotalBurst, values.NameTotalPerMinute);

        static void Drop<TKey>(Dictionary<TKey, Bucket> table, long now, int burst, int perMinute) where TKey : notnull
        {
            List<TKey>? full = null;
            foreach (var (key, bucket) in table)
                if (bucket.WouldBeFull(now, burst, perMinute))
                    (full ??= []).Add(key);
            if (full is null)
                return;
            foreach (var key in full)
                table.Remove(key);
        }
    }

    /// <summary>A login: the name tokens it spent come back, and its name at its address is known.</summary>
    private static void Succeeded(string name, AddressKey address, Spent spent, LoginLimitOptions values)
    {
        var now = Clock();
        var pair = new NameAtAddress(name, address);
        lock (Gate)
        {
            if ((spent & Spent.Pair) != 0 && ByPair.TryGetValue(pair, out var forPair))
                forPair.Give(now, values.NameBurst, values.NamePerMinute);
            if ((spent & Spent.Name) != 0 && ByName.TryGetValue(name, out var forName))
                forName.Give(now, values.NameTotalBurst, values.NameTotalPerMinute);
            if (Known.ContainsKey(pair) || Known.Count < (TableLimitHook ?? TableLimit))
            {
                Known[pair] = now;
                return;
            }
            // A full table drops the name it has known the longest without a login.
            var oldest = default(NameAtAddress);
            var stamp = long.MaxValue;
            foreach (var (key, last) in Known)
            {
                if (last < stamp)
                {
                    stamp = last;
                    oldest = key;
                }
            }
            Known.Remove(oldest);
            Known[pair] = now;
            _windowForgotten++;
        }
    }

    private static async Task HoldToFloorAsync(long came, LoginLimitOptions values, CancellationToken cancellationToken)
    {
        var wait = values.RejectFloorMs - (Clock() - came);
        if (wait <= 0)
            return;
        Interlocked.Increment(ref _floored);
        // A timer can fire up to one system tick (~16 ms on Windows) before its time: the answer waits again until the floor has passed on
        // this clock.
        while (wait > 0)
        {
            await Delay(TimeSpan.FromMilliseconds(wait), cancellationToken);
            wait = values.RejectFloorMs - (Clock() - came);
        }
    }

    private static byte[] Refusal(LoginSessionContext session, byte[] packet)
    {
        session.AccountId = 0;
        session.EulaAccepted = false;
        session.AdvertisedSlotIds.Clear();
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)LoginOpcode.AccountLogin);
        writer.WriteInt32(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)));
        writer.WriteInt32(NotResponding);
        return writer.ToArray();
    }

    private static bool IsLogin(byte[] answer) =>
        answer.Length >= 10 &&
        BinaryPrimitives.ReadUInt16BigEndian(answer) == (ushort)LoginOpcode.AccountLogin &&
        BinaryPrimitives.ReadInt32BigEndian(answer.AsSpan(6)) == 1;

    /// <summary>The account name as the processor reads it (01:01: sequence, a word, the name), or null when it cannot.</summary>
    private static string? NameOf(byte[] packet)
    {
        var reader = new NetworkPacketReader(packet);
        return reader.TryReadUInt16(out _) && reader.TryReadInt32(out _) && reader.TryReadInt32(out _) &&
               reader.TryReadNullTerminatedUtf8(128, out var name)
            ? name
            : null;
    }

    private static IPEndPoint? RemoteOf(long connectionId, TcpClient client)
    {
        try
        {
            return client.Client.RemoteEndPoint as IPEndPoint;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // A peer gone while its 01:01 came: the request counts under the unknown address.
            var unreadable = Interlocked.Increment(ref _unreadable);
            Interlocked.Increment(ref _windowUnreadable);
            if (TryLine(out var hidden))
                LastChance.GuardedLine(error: false, $"Login[{connectionId}] peer address could not be read ({exception.GetType().Name}: " +
                    $"{exception.Message}); its 0x0101 counts under an unknown address (loginLimits; {unreadable} since the start" +
                    (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
            return null;
        }
    }

    private static bool TryLine(out long hidden)
    {
        var now = Clock();
        lock (LineGate)
        {
            if (now - _lastLine < (long)LinePeriod.TotalMilliseconds)
            {
                _hidden++;
                hidden = 0;
                return false;
            }
            _lastLine = now;
            hidden = _hidden;
            _hidden = 0;
            return true;
        }
    }

    private static void WriteRefusal(long connectionId, AddressKey address, Verdict verdict, LoginLimitOptions values)
    {
        var refused = Interlocked.Increment(ref _refused);
        if (verdict == Verdict.ByAddress)
            Interlocked.Increment(ref _refusedByAddress);
        else if (verdict == Verdict.ByName)
            Interlocked.Increment(ref _refusedByName);
        else
            Interlocked.Increment(ref _refusedByNameTotal);
        if (!TryLine(out var hidden))
            return;
        var limit = verdict switch
        {
            Verdict.ByAddress => $"its address has no account login left ({values.AddressBurst} at once, {values.AddressPerMinute} a minute)",
            Verdict.ByName => $"its account name has no login left at that address ({values.NameBurst} at once, {values.NamePerMinute} a minute)",
            _ => $"its account name has no login left over every address ({values.NameTotalBurst} at once, {values.NameTotalPerMinute} a minute)",
        };
        // Neither the name nor the password goes into the line: 01:01 carries the account credentials.
        LastChance.GuardedLine(error: false, $"Login[{connectionId}] 0x0101 from {address} answered {NotResponding}: {limit} " +
            $"(loginLimits; {refused} since the start" + (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
    }

    private static void WriteUntracked()
    {
        if (!TryLine(out var hidden))
            return;
        LastChance.GuardedLine(error: false, $"Login limits: a table is full ({TableLimitHook ?? TableLimit} keys); an account login " +
            $"went unlimited by its address or name (loginLimits; {Untracked} since the start" +
            (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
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
            LastChance.GuardedLine(error: false, $"Login limits summary failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>A token bucket in milliseconds; read and changed under <see cref="Gate"/> only.</summary>
    private sealed class Bucket(int burst, long now)
    {
        private double _tokens = burst;
        private long _stamp = now;

        public bool TryTake(long now, int burst, int perMinute)
        {
            Refill(now, burst, perMinute);
            if (_tokens < 1)
                return false;
            _tokens -= 1;
            return true;
        }

        public void Give(long now, int burst, int perMinute)
        {
            Refill(now, burst, perMinute);
            _tokens = Math.Min(burst, _tokens + 1);
        }

        public bool WouldBeFull(long now, int burst, int perMinute) =>
            _tokens + Math.Max(0, now - _stamp) * (perMinute / 60_000.0) >= burst;

        private void Refill(long now, int burst, int perMinute)
        {
            if (now > _stamp)
            {
                _tokens = Math.Min(burst, _tokens + (now - _stamp) * (perMinute / 60_000.0));
                _stamp = now;
            }
            else if (_tokens > burst)
            {
                _tokens = burst;
            }
        }
    }
}
