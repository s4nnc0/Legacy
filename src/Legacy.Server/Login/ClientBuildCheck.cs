using System.Buffers.Binary;
using System.Diagnostics;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Login;

/// <summary><see cref="ClientBuildTestingRule"/>: whether the Login server accepts only an updated client.</summary>
public static class ClientBuildCheck
{
    /// <summary>The 02:04 version an updated client sends.</summary>
    public const int Required = 10001;

    public const int Original = 10000;

    public const int OutdatedResult = -42402;

    /// <summary>The length of the client's 02:04: opcode, sequence, the count byte and three i32.</summary>
    public const int NoticeLength = 19;

    /// <summary>The offset of the version in 02:04: after the opcode, the sequence, the count byte and 0x000F715D.</summary>
    public const int VersionOffset = 11;

    /// <summary>At most one refusal line in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    private static volatile ClientBuildTestingRule _rule = ClientBuildTestingRule.Any;
    private static long _refusedNotices;
    private static long _refusedLogins;
    private static long _hidden;
    private static long _nextLine = long.MinValue;

    /// <summary>The rule of every Login connection afterwards (testing.clientBuild, set once at start in both roles).</summary>
    public static ClientBuildTestingRule Rule => _rule;

    public static bool Enforced => _rule == ClientBuildTestingRule.Updated;

    /// <summary>02:04 answered -42402 since the start.</summary>
    public static long RefusedNotices => Interlocked.Read(ref _refusedNotices);

    /// <summary>01:01 answered -40142 here since the start.</summary>
    public static long RefusedLogins => Interlocked.Read(ref _refusedLogins);

    internal static Func<long> Clock { get; set; } = static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(ClientBuildTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.clientBuild must be any or updated; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.clientBuild.</summary>
    public static string StartLine(ClientBuildTestingRule rule) =>
        $"Client build check: {rule} (" + (rule == ClientBuildTestingRule.Updated
            ? $"02:04 version >= {Required}; an older client is answered -42402 and its 01:01 refused"
            : "02:04 and 01:01 are answered whatever the version") + ").";

    public static byte[]? Refusal(LoginSessionContext context, ushort opcode, byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(packet);
        if (opcode == (ushort)LoginOpcode.LoginNotice)
        {
            if (packet.Length != NoticeLength)
                return null;
            var version = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(VersionOffset, 4));
            context.ClientBuild = version;
            if (version >= Required)
                return null;
            Interlocked.Increment(ref _refusedNotices);
            WriteRefusal(context.ConnectionId, $"refused 0x0204: client build {version} is older than {Required}, answered {OutdatedResult}");
            return BuildOutdated(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2, 4)));
        }
        if (opcode != (ushort)LoginOpcode.AccountLogin || packet.Length < 6 || context.ClientBuild >= Required)
            return null;
        context.AccountId = 0;
        context.EulaAccepted = false;
        context.AdvertisedSlotIds.Clear();
        Interlocked.Increment(ref _refusedLogins);
        // Neither the account name nor the password goes into the line: 01:01 carries the account credentials.
        WriteRefusal(context.ConnectionId, $"refused 0x0101: no 02:04 of client build {Required} or newer came first, " +
            $"answered {Runtime.GameControl.MaintenanceResult} before the account is read");
        return Runtime.GameControl.BuildMaintenanceRefusal(BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2, 4)));
    }

    /// <summary>02 04 | sequence | -42402: the refusal's 10 bytes.</summary>
    internal static byte[] BuildOutdated(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)LoginOpcode.LoginNotice);
        writer.WriteInt32(sequence);
        writer.WriteInt32(OutdatedResult);
        return writer.ToArray();
    }

    private static void WriteRefusal(long connectionId, string what)
    {
        if (!TryLine(out var hidden))
            return;
        LastChance.GuardedLine(error: false, $"Login[{connectionId}] {what} (testing.clientBuild updated; {RefusedNotices} 02:04 and " +
            $"{RefusedLogins} 01:01 refused since the start" + (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
    }

    /// <summary>Whether this refusal writes a line, and how many were not written since the last one (no lock: one exchange).</summary>
    private static bool TryLine(out long hidden)
    {
        var now = Clock();
        var next = Interlocked.Read(ref _nextLine);
        if (now >= next && Interlocked.CompareExchange(ref _nextLine, now + (long)LinePeriod.TotalMilliseconds, next) == next)
        {
            hidden = Interlocked.Exchange(ref _hidden, 0);
            return true;
        }
        Interlocked.Increment(ref _hidden);
        hidden = 0;
        return false;
    }
}
