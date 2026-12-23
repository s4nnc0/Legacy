using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.Transport;

namespace Legacy.Server.Login;

public static class LoginStoragePolicy
{
    /// <summary>The 01:01 result whose message (0x100112) asks the player to wait and try again.</summary>
    public const int NotResponding = -30105;

    /// <summary>How often refusals left out of the one-a-second line are written as a count.</summary>
    public static readonly TimeSpan FlushPeriod = TimeSpan.FromSeconds(60);

    private static readonly object LineGate = new();
    private static readonly object TimerGate = new();
    private static LoginStorageTestingRule _rule = LoginStorageTestingRule.Close;
    private static long _lastLine = long.MinValue / 2;
    private static int _unwritten;
    private static long _refused;
    private static ITimer? _flushTimer;
    private static int _exitHooked;
    private static int _flushFailures;

    public static LoginStorageTestingRule Rule => _rule;

    /// <summary>The first test of the hook: false under close.</summary>
    public static bool Refuse => _rule == LoginStorageTestingRule.Refuse;

    /// <summary>Refusals since the start.</summary>
    internal static long Refused => Interlocked.Read(ref _refused);

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    public static void Use(LoginStorageTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loginStorage must be close or refuse; the configuration gives {rule:D}.");
        lock (TimerGate)
        {
            _rule = rule;
            if (rule == LoginStorageTestingRule.Refuse)
            {
                _flushTimer ??= Timers.CreateTimer(static _ => FlushFromTimer(), null, FlushPeriod, FlushPeriod);
            }
            else if (_flushTimer is { } timer)
            {
                _flushTimer = null;
                timer.Dispose();
            }
        }
        // Registered once, outside the timer's lock.
        if (rule == LoginStorageTestingRule.Refuse && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("Login refusal count", Flush);
        if (rule == LoginStorageTestingRule.Close)
            Flush();
    }

    public static bool Takes(ushort opcode) =>
        opcode is (ushort)LoginOpcode.AccountLogin or (ushort)LoginOpcode.CharacterCreation;

    /// <summary>
    /// The read loop's call for 01:01 and 03:01 (on the login workers when they take it), with a storage IOException answered as a refusal.
    /// </summary>
    public static async Task<byte[]> ProcessAsync(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        CancellationToken cancellationToken)
    {
        var opcode = packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : (ushort)0;
        try
        {
            if (AccountLoginWorkers.Takes(opcode))
                return await AccountLoginWorkers.ProcessAsync(processor, session, packet, cancellationToken);
            return processor.Process(session, packet);
        }
        catch (IOException exception) when (packet.Length >= 6 && Takes(opcode))
        {
            return Refusal(session, packet, opcode, exception);
        }
    }

    private static byte[] Refusal(LoginSessionContext session, byte[] packet, ushort opcode, IOException exception)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        Interlocked.Increment(ref _refused);
        byte[] reply;
        if (opcode == (ushort)LoginOpcode.AccountLogin)
        {
            session.AccountId = 0;
            session.EulaAccepted = false;
            session.AdvertisedSlotIds.Clear();
            var writer = new NetworkPacketWriter();
            writer.WriteUInt16((ushort)LoginOpcode.AccountLogin);
            writer.WriteInt32(sequence);
            writer.WriteInt32(NotResponding);
            reply = writer.ToArray();
        }
        else
        {
            reply = LoginWireCodec.BuildCreationResult(sequence, -1, 0);
        }
        // The packet's bytes stay out of the line: 01:01 carries the account credentials.
        var now = Clock();
        int unwritten;
        lock (LineGate)
        {
            if (now - _lastLine < 1000 && now >= _lastLine)
            {
                _unwritten++;
                return reply;
            }
            _lastLine = now;
            unwritten = _unwritten;
            _unwritten = 0;
        }
        var message = exception.Message.Length > 160 ? exception.Message[..160] + "..." : exception.Message;
        ConsoleLog.Warning($"Login[{session.ConnectionId}] 0x{opcode:X4} ({packet.Length} B) refused, the storage failed: " +
            $"{exception.GetType().Name}: {message} (loginStorage; {Refused} since the start" +
            (unwritten > 0 ? $"; {unwritten} more refusals since the last line" : "") + ")");
        return reply;
    }

    /// <summary>The refusals the one-a-second limit left out since the last line, as one line, when there are any.</summary>
    internal static void Flush()
    {
        int unwritten;
        lock (LineGate)
        {
            unwritten = _unwritten;
            _unwritten = 0;
        }
        var failures = Interlocked.Exchange(ref _flushFailures, 0);
        if (unwritten == 0 && failures == 0)
            return;
        ConsoleLog.Warning($"Login: {unwritten} more refusals since the last line, the storage failed (loginStorage; " +
            $"{Refused} since the start" + (failures > 0 ? $"; {failures} flushes not written" : "") + ")");
    }

    private static void FlushFromTimer()
    {
        try
        {
            Flush();
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _flushFailures);
            try
            {
                ConsoleLog.Warning($"Login refusal count not written: {exception.GetType().Name}: {exception.Message} (loginStorage)");
            }
            catch (Exception)
            {
                // The console itself failed; the next flush line carries the count.
            }
        }
    }
}
