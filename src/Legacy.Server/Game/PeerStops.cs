using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary><see cref="PeerStopsTestingRule"/>: how another player's stop reaches the others of its Generic scene.</summary>
public static class PeerStops
{
    /// <summary>680D: the client's stop of a remote body.</summary>
    public const ushort StopOpcode = 0x680D;

    public const int StopLength = 12;

    /// <summary>The span of one "Peer motion" line.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private static readonly object TimerGate = new();
    private static volatile PeerStopsTestingRule _rule = PeerStopsTestingRule.Walk;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static long _walks, _stops, _summaryFailures;

    public static PeerStopsTestingRule Rule => _rule;

    /// <summary>The first test of every hook: false under walk.</summary>
    public static bool Relayed => _rule == PeerStopsTestingRule.Stop;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>The rule of every movement relayed afterwards; a number outside the enum is refused and the rule stays.</summary>
    public static void Use(PeerStopsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.peerStops must be walk or stop; the configuration gives {rule:D}.");
        var stop = rule == PeerStopsTestingRule.Stop;
        lock (TimerGate)
        {
            _rule = rule;
            if (stop)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, Window, Window);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop of the process instead of losing up to a minute (registered once).
        if (stop && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("peer motion/min", Flush);
        if (!stop)
            Flush();
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"Peer stops: {_rule} (" + (Relayed
            ? "another player's 030C reaches the others of its Generic scene as 680D (id, x, z, height, heading: " +
              "the client takes the body to the point at up to 1680 world/s, no lead, no floor, and stops it there), its 030D as " +
              "680E with its speed unchanged; under gamePushes ordered a 680D is a body push of its id (no 680E of that body " +
              "replaces another across it, none is written once its recipient changed scene), under sceneEntry reconcile it is " +
              "measured as a 680E (680F first for a body the client does not hold, left out or a 6810 for a body not in the " +
              $"scene); one \"Peer motion\" line every {Window.TotalSeconds:0} s with the walks and stops relayed"
            : "another player's 030C reaches the others as 680E with speed 0: the client walks the body to the point " +
              "at its floor of 35.49 world/s with the slow locomotion") + ").";

    /// <summary>
    /// 680D for a peer: the opcode, the id, the stop point and its height and heading, the 030C body with the id in place of the sequence.
    /// </summary>
    public static byte[] BuildStop(int entityId, SceneSpawn pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(StopOpcode);
        writer.WriteInt32(entityId);
        writer.WriteInt16(pose.X);
        writer.WriteInt16(pose.Z);
        writer.WriteByte(pose.Height);
        writer.WriteByte(pose.Heading);
        return writer.ToArray();
    }

    /// <summary>
    /// Under stop, the packet of one movement <see cref="ScenePresence"/> relays to the others of the mover's scene: 680D for a 030C, for a
    /// 030D the 680E of before (its speed capped at short.MaxValue).
    /// </summary>
    internal static byte[] Relay(int entityId, SceneSpawn pose, bool stopped, ushort speed)
    {
        var packet = stopped
            ? BuildStop(entityId, pose)
            : ScenePresence.BuildWalk(entityId, pose, (short)Math.Min((int)speed, short.MaxValue));
        if (stopped)
            Interlocked.Increment(ref _stops);
        else
            Interlocked.Increment(ref _walks);
        return packet;
    }

    /// <summary>Under stop, whether a pushed packet is a 680D, which <see cref="PeerInterest"/> measures as a 680E.</summary>
    internal static bool AsWalk(byte[] packet) =>
        Relayed && packet is { Length: >= 2 } && BinaryPrimitives.ReadUInt16BigEndian(packet) == StopOpcode;

    private static void SummaryFromTimer()
    {
        try
        {
            Flush();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _summaryFailures);
            LastChance.GuardedLine(error: false, $"Peer motion summary not written: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>The counts since the last line as one line, when a movement was relayed; then a new window.</summary>
    internal static void Flush()
    {
        var walks = Interlocked.Exchange(ref _walks, 0);
        var stops = Interlocked.Exchange(ref _stops, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (walks == 0 && stops == 0 && failures == 0)
            return;
        ConsoleLog.Info($"Peer motion: {walks} walks, {stops} stops" +
            (failures > 0 ? $", {failures} summaries not written" : "") + " (peerStops).");
    }
}
