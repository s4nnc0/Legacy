using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>What the Game read loop does with one packet before the connection's login (<see cref="PreAuthScene.Route"/>).</summary>
public enum PreAuthRoute
{
    /// <summary>The gameLoginStorage hook, then the handler.</summary>
    AsBefore,

    /// <summary>The handler at once, without the storage wait (a 00:01 nothing in memory admits: its answer is -1).</summary>
    Handler,

    /// <summary>The connection closes before the handler and before any storage read.</summary>
    Close,
}

public static class PreAuthScene
{
    /// <summary>The -1 answers to a 00:01 without its admission in memory one connection gets; its next 00:01 closes it.</summary>
    public const int RefusedLogins = 3;

    /// <summary>Lines a second over all connections; the rest are counted and named in the next line.</summary>
    internal const int LinesPerSecond = 20;

    private static readonly ConditionalWeakTable<GameSessionContext, StrongBox<int>> Refusals = new();
    private static readonly object LineGate = new();
    private static volatile PreAuthSceneTestingRule _rule = PreAuthSceneTestingRule.Off;
    private static long _closed;
    private static long _closedAfterLogins;
    private static long _storageSkipped;
    private static long _lineSecond = long.MinValue;
    private static int _lines;
    private static int _unwritten;

    public static PreAuthSceneTestingRule Rule => _rule;

    /// <summary>The first test of the read loop's hook: false under Off.</summary>
    public static bool On => _rule == PreAuthSceneTestingRule.Refuse;

    /// <summary>Connections closed for a packet other than 00:01, 01:01 and 7F:01 before the login, since the start.</summary>
    internal static long Closed => Interlocked.Read(ref _closed);

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    public static void Use(PreAuthSceneTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.preAuthScene must be off or refuse; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of the rule.</summary>
    public static string StartLine(PreAuthSceneTestingRule rule) =>
        $"Pre-login Game packets: {rule} (" + (rule == PreAuthSceneTestingRule.Refuse
            ? "before a Game connection's login only 00:01, 01:01 and 7F:01 run; any other packet closes the connection before " +
              "its handler and any storage read; a 00:01 whose Login ticket, return lease or Teleport lease is not in memory runs " +
              $"its handler at once (answer -1) without the storage wait; after {RefusedLogins} such answers the next 00:01 closes " +
              $"the connection; at most {LinesPerSecond} lines a second"
            : "every packet before the login runs its handler, a scene change under gameLoginStorage wait after a storage read") + ").";

    /// <summary>The route of one packet of <paramref name="session"/>.</summary>
    public static PreAuthRoute Route(GameSessionContext session, byte[] packet, GameProtocolProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(processor);
        if (!On || session.CharacterId > 0)
            return PreAuthRoute.AsBefore;
        var opcode = packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : -1;
        if (opcode is (int)GameOpcode.Heartbeat or (int)GameOpcode.ClientProtocolReport)
            return PreAuthRoute.AsBefore;
        if (opcode != (int)GameOpcode.Login)
        {
            Interlocked.Increment(ref _closed);
            Line($"Game[{session.ConnectionId}] {Describe(opcode)} before the login refused; the connection closes before its " +
                "handler and any storage read (preAuthScene)");
            return PreAuthRoute.Close;
        }
        if (processor.MayAdmit(session, packet))
            return PreAuthRoute.AsBefore;
        var refused = Interlocked.Increment(ref Refusals.GetValue(session, static _ => new StrongBox<int>()).Value);
        if (refused > RefusedLogins)
        {
            Interlocked.Increment(ref _closedAfterLogins);
            Line($"Game[{session.ConnectionId}] 0x0001 after {RefusedLogins} refused logins on this connection; the connection " +
                "closes (preAuthScene)");
            return PreAuthRoute.Close;
        }
        Interlocked.Increment(ref _storageSkipped);
        return PreAuthRoute.Handler;
    }

    private static string Describe(int opcode) => opcode < 0 ? "a packet without an opcode" : $"0x{opcode:X4}";

    private static void Line(string text)
    {
        var second = Clock() / 1000;
        int unwritten;
        lock (LineGate)
        {
            if (second != _lineSecond)
            {
                _lineSecond = second;
                _lines = 0;
            }
            if (++_lines > LinesPerSecond)
            {
                _unwritten++;
                return;
            }
            unwritten = _unwritten;
            _unwritten = 0;
        }
        ConsoleLog.Warning(unwritten == 0 ? text : $"{text}; {unwritten} more lines of preAuthScene left out before this one");
    }
}
