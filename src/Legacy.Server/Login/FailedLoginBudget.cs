using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.Transport;

namespace Legacy.Server.Login;

public static class FailedLoginBudget
{
    /// <summary>The 01:01 result of a wrong password, an unknown name and a banned account (LoginProtocolProcessor).</summary>
    public const int Rejected = -32313;

    /// <summary>Keys each table holds at most.</summary>
    public const int TableLimit = 16_384;

    /// <summary>The length of the day the budget refills over, in milliseconds; also the credits of one token.</summary>
    public const long DayMilliseconds = 86_400_000;

    /// <summary>At most one line in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    private static readonly object Gate = new();
    private static readonly object LineGate = new();
    private static readonly Dictionary<string, Bucket> ByName = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string Name, AddressKey Address), long> Known = new();
    private static long _lastSweep = long.MinValue / 2;
    private static long _lastLine = long.MinValue / 2;
    private static long _hidden;
    private static long _calls;
    private static long _refused;
    private static long _spent;
    private static long _untracked;
    private static long _forgotten;

    /// <summary>The first test of the hook in the Login read loop: Enforce with a daily limit above 0.</summary>
    public static bool Active => PasswordPolicy.Active && PasswordPolicy.Values.FailedLoginsPerDay > 0;

    /// <summary>01:01 requests answered -30105 here since the start.</summary>
    public static long Refused => Interlocked.Read(ref _refused);

    /// <summary>Tokens kept spent by a -32313 answer since the start.</summary>
    public static long Spent => Interlocked.Read(ref _spent);

    /// <summary>01:01 requests a full table left unlimited here.</summary>
    public static long Untracked => Interlocked.Read(ref _untracked);

    /// <summary>Known names at an address dropped for room.</summary>
    public static long Forgotten => Interlocked.Read(ref _forgotten);

    internal static Func<long> Clock { get; set; } = static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    internal static Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = static (wait, token) => Task.Delay(wait, token);

    internal static int? TableLimitHook { get; set; }

    /// <summary>The read loop hands only the account login here.</summary>
    public static bool Takes(ushort opcode) => opcode == (ushort)LoginOpcode.AccountLogin;

    /// <summary>The Login read loop's call for 01:01 under Enforce, with the connection the request came on.</summary>
    public static Task<byte[]> ProcessAsync(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        IPEndPoint? remote;
        try
        {
            remote = client.Client.RemoteEndPoint as IPEndPoint;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // A peer gone while its 01:01 came: the request counts under the unknown address.
            remote = null;
        }
        return ProcessAsync(processor, session, packet, AddressKey.Of(remote), cancellationToken);
    }

    /// <summary>
    /// The daily limit, then the read loop's own way (loginLimits under perAddress, else its chain, with the connection's address).
    /// </summary>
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
        var values = PasswordPolicy.Values;
        var name = packet.Length >= 6 && NameOf(packet) is { } read ? LoginLimits.NameKey(read) : null;
        if (name is null)
            return await Next(processor, session, packet, address, cancellationToken);
        var verdict = Take(name, address, values.FailedLoginsPerDay, came);
        if (verdict == Verdict.Refused)
        {
            var refusal = Refusal(session, packet);
            WriteRefusal(session.ConnectionId, address, values.FailedLoginsPerDay);
            await HoldToFloorAsync(came, values.RejectFloorMs, cancellationToken);
            return refusal;
        }
        byte[] answer;
        try
        {
            answer = await Next(processor, session, packet, address, cancellationToken);
        }
        catch
        {
            if (verdict == Verdict.Taken)
                GiveBack(name, values.FailedLoginsPerDay);
            throw;
        }
        if (IsLogin(answer))
        {
            if (verdict == Verdict.Taken)
                GiveBack(name, values.FailedLoginsPerDay);
            MarkKnown(name, address);
        }
        else if (verdict == Verdict.Taken)
        {
            if (ResultOf(answer) == Rejected)
                Interlocked.Increment(ref _spent);
            else
                GiveBack(name, values.FailedLoginsPerDay);
        }
        return answer;
    }

    private enum Verdict
    {
        Taken,
        Known,
        Untracked,
        Refused,
    }

    /// <summary>The read loop's own way for 01:01 after this hook: loginLimits under perAddress, else its chain.</summary>
    private static Task<byte[]> Next(LoginProtocolProcessor processor, LoginSessionContext session, byte[] packet, AddressKey address,
        CancellationToken cancellationToken) =>
        LoginLimits.Active
            ? LoginLimits.ProcessAsync(processor, session, packet, address, cancellationToken)
            : LoginLimits.Chain(processor, session, packet, cancellationToken);

    private static Verdict Take(string name, AddressKey address, int perDay, long now)
    {
        var untracked = false;
        Verdict verdict;
        lock (Gate)
        {
            if (Known.ContainsKey((name, address)))
                return Verdict.Known;
            if (!ByName.TryGetValue(name, out var bucket))
            {
                var limit = TableLimitHook ?? TableLimit;
                if (ByName.Count >= limit && now - _lastSweep >= (long)LinePeriod.TotalMilliseconds)
                    Sweep(now, perDay);
                if (ByName.Count >= limit)
                    untracked = true;
                else
                    ByName[name] = bucket = new Bucket(perDay, now);
            }
            verdict = untracked ? Verdict.Untracked : bucket!.TryTake(now, perDay) ? Verdict.Taken : Verdict.Refused;
        }
        if (untracked)
        {
            var count = Interlocked.Increment(ref _untracked);
            if (TryLine(out var hidden))
                LastChance.GuardedLine(error: false, $"Failed login budget: the table is full ({TableLimitHook ?? TableLimit} names); an " +
                    $"account login went unlimited by its daily budget (passwordPolicy; {count} since the start" +
                    (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
        }
        return verdict;
    }

    private static void GiveBack(string name, int perDay)
    {
        var now = Clock();
        lock (Gate)
            if (ByName.TryGetValue(name, out var bucket))
                bucket.Give(now, perDay);
    }

    private static void MarkKnown(string name, AddressKey address)
    {
        var now = Clock();
        var limit = TableLimitHook ?? TableLimit;
        lock (Gate)
        {
            var key = (name, address);
            if (Known.ContainsKey(key) || Known.Count < limit)
            {
                Known[key] = now;
                return;
            }
            // A full table drops the name it has known the longest without a login.
            var oldest = default((string, AddressKey));
            var stamp = long.MaxValue;
            foreach (var (candidate, last) in Known)
            {
                if (last < stamp)
                {
                    stamp = last;
                    oldest = candidate;
                }
            }
            Known.Remove(oldest);
            Known[key] = now;
            _forgotten++;
        }
    }

    /// <summary>Drops every bucket that would be full now (the same as no bucket).</summary>
    private static void Sweep(long now, int perDay)
    {
        _lastSweep = now;
        List<string>? full = null;
        foreach (var (key, bucket) in ByName)
            if (bucket.Peek(now, perDay) >= perDay * DayMilliseconds)
                (full ??= []).Add(key);
        if (full is null)
            return;
        foreach (var key in full)
            ByName.Remove(key);
    }

    private static async Task HoldToFloorAsync(long came, int floor, CancellationToken cancellationToken)
    {
        var wait = floor - (Clock() - came);
        // A timer can fire up to one system tick before its time: the answer waits again until the floor has passed.
        while (wait > 0)
        {
            await Delay(TimeSpan.FromMilliseconds(wait), cancellationToken);
            wait = floor - (Clock() - came);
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
        writer.WriteInt32(LoginStoragePolicy.NotResponding);
        return writer.ToArray();
    }

    private static bool IsLogin(byte[] answer) => ResultOf(answer) == 1;

    private static int? ResultOf(byte[] answer) =>
        answer.Length >= 10 && BinaryPrimitives.ReadUInt16BigEndian(answer) == (ushort)LoginOpcode.AccountLogin
            ? BinaryPrimitives.ReadInt32BigEndian(answer.AsSpan(6))
            : null;

    /// <summary>The account name as the processor reads it (01:01: sequence, a word, the name), or null when it cannot.</summary>
    private static string? NameOf(byte[] packet)
    {
        var reader = new NetworkPacketReader(packet);
        return reader.TryReadUInt16(out _) && reader.TryReadInt32(out _) && reader.TryReadInt32(out _) &&
               reader.TryReadNullTerminatedUtf8(128, out var name)
            ? name
            : null;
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

    private static void WriteRefusal(long connectionId, AddressKey address, int perDay)
    {
        var refused = Interlocked.Increment(ref _refused);
        if (!TryLine(out var hidden))
            return;
        // Neither the name nor the password goes into the line: 01:01 carries the account credentials.
        LastChance.GuardedLine(error: false, $"Login[{connectionId}] 0x0101 from {address} answered {LoginStoragePolicy.NotResponding}: its " +
            $"account name has no refused login left today ({perDay} a day over every address) (passwordPolicy; {refused} since the start" +
            (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
    }

    private sealed class Bucket(int perDay, long now)
    {
        private long _credits = perDay * DayMilliseconds;
        private long _stamp = now;

        public bool TryTake(long now, int perDay)
        {
            Refill(now, perDay);
            if (_credits < DayMilliseconds)
                return false;
            _credits -= DayMilliseconds;
            return true;
        }

        public void Give(long now, int perDay)
        {
            Refill(now, perDay);
            _credits = Math.Min(perDay * DayMilliseconds, _credits + DayMilliseconds);
        }

        /// <summary>The credits the bucket holds at <paramref name="now"/>, without changing it.</summary>
        public long Peek(long now, int perDay)
        {
            var capacity = perDay * DayMilliseconds;
            var elapsed = Math.Max(0, now - _stamp);
            // Elapsed * perDay passes the capacity long before it can overflow: compare by division first.
            return elapsed >= capacity / Math.Max(1, perDay) ? capacity : Math.Min(capacity, _credits + elapsed * perDay);
        }

        private void Refill(long now, int perDay)
        {
            _credits = Peek(now, perDay);
            if (now > _stamp)
                _stamp = now;
        }
    }
}
