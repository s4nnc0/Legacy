using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>A class-01 town NPC that walks one straight segment back and forth.</summary>
public sealed record PedestrianRoute(int SceneKey, int EntityId, short StartX, short StartZ, short EndX, short EndZ,
    int Speed, int PauseMilliseconds)
{
    public double Length => Math.Sqrt(Math.Pow(EndX - StartX, 2) + Math.Pow(EndZ - StartZ, 2));
    public int WalkMilliseconds => (int)Math.Ceiling(Length / Speed * 1000.0);
    public int CycleMilliseconds => 2 * (WalkMilliseconds + PauseMilliseconds);
}

/// <summary>Where a pedestrian is at one instant of its cycle.</summary>
public readonly record struct PedestrianPose(double X, double Z, byte Heading, bool Walking, double Remaining,
    int ToX, int ToZ, int FromX, int FromZ);

/// <summary>Server side of class-01 walking.</summary>
public static class CityPedestrians
{
    public const int WalkSpeed = 17;
    public const int ReportIntervalMilliseconds = 1000;
    public const int FirstReportDelayMilliseconds = 250;
    public const int HorizonMilliseconds = 60_000;
    public const int RearmBelowMilliseconds = 30_000;
    public const byte GroundSnapHeight = 255;

    // Wei West Plaza.
    private static readonly PedestrianRoute[] Routes =
    [
        new(0x00030102, 0x01010105, 1400, 1720, 1210, 1500, WalkSpeed, 5000),
        new(0x00030102, 0x01010106, 1180, 1620, 1309, 1773, WalkSpeed, 6000),
        // Central and East Plazas and Wu West Plaza (CityNpcRoster.Town).
        new(0x00030103, 0x01010C10, 2060, 2280, 2003, 2493, WalkSpeed, 5000),
        new(0x00030103, 0x01010C11, 2480, 1980, 2423, 2193, WalkSpeed, 6000),
        new(0x00030104, 0x01010D10, 1680, 1380, 1836, 1536, WalkSpeed, 7000),
        new(0x00030104, 0x01010D11, 2220, 1800, 2440, 1800, WalkSpeed, 5000),
        new(0x00030202, 0x01010710, 2280, 1980, 2089, 2090, WalkSpeed, 6000),
        new(0x00030202, 0x01010711, 2340, 2280, 2531, 2390, WalkSpeed, 7000),
        new(0x00030203, 0x01010810, 2860, 3240, 2917, 3453, WalkSpeed, 5000),
        new(0x00030203, 0x01010811, 3220, 3000, 3440, 3000, WalkSpeed, 6000),
        new(0x00030204, 0x01010910, 2040, 2300, 2253, 2357, WalkSpeed, 7000),
        new(0x00030204, 0x01010911, 1800, 1880, 2020, 1880, WalkSpeed, 5000),
        new(0x00030303, 0x01010A10, 2180, 1920, 2393, 1977, WalkSpeed, 6000),
        new(0x00030303, 0x01010A11, 1820, 2040, 1930, 2231, WalkSpeed, 7000),
        new(0x00030304, 0x01010B10, 2400, 1920, 2556, 2076, WalkSpeed, 5000),
        new(0x00030304, 0x01010B11, 1980, 1980, 2193, 2037, WalkSpeed, 6000),
    ];

    private sealed class WalkState
    {
        public required WorldSnapshot World { get; init; }
        public required int Account { get; init; }
        public required int Character { get; init; }
        public required int Scene { get; init; }
        public CancellationTokenSource Cancellation { get; set; } = new();
        public long NextTick { get; set; }
        public long ScheduledUntil { get; set; }
        public bool Restart { get; set; }
        public bool Fresh { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, WalkState> States = new();
    private static readonly long Epoch = Environment.TickCount64;

    public static IReadOnlyList<PedestrianRoute> All => Routes;

    public static long Now => Environment.TickCount64;

    public static bool TryGetRoute(int sceneKey, int entityId, out PedestrianRoute route)
    {
        route = Routes.FirstOrDefault(candidate => candidate.SceneKey == sceneKey && candidate.EntityId == entityId)!;
        return route is not null;
    }

    public static IEnumerable<PedestrianRoute> ForScene(int sceneKey) => Routes.Where(route => route.SceneKey == sceneKey);

    /// <summary>Pose at an absolute clock value; every session derives it from the same epoch.</summary>
    public static PedestrianPose PoseAt(PedestrianRoute route, long now) => Pose(route, Math.Max(0, now - Epoch));

    public static PedestrianPose Pose(PedestrianRoute route, long elapsed)
    {
        var walk = route.WalkMilliseconds;
        var phase = elapsed % route.CycleMilliseconds;
        var outbound = phase < walk + route.PauseMilliseconds;
        var (fromX, fromZ, toX, toZ) = outbound
            ? (route.StartX, route.StartZ, route.EndX, route.EndZ)
            : (route.EndX, route.EndZ, route.StartX, route.StartZ);
        var legTime = outbound ? phase : phase - walk - route.PauseMilliseconds;
        var heading = CityNpcRoster.HeadingToward(fromX, fromZ, toX, toZ);
        if (legTime >= walk)
            return new(toX, toZ, heading, false, 0, toX, toZ, fromX, fromZ);
        var fraction = (double)legTime / walk;
        return new(fromX + (toX - fromX) * fraction, fromZ + (toZ - fromZ) * fraction, heading, true,
            route.Length * (1 - fraction), toX, toZ, fromX, fromZ);
    }

    /// <summary>680E: u16 opcode, u32 entity, i16 x, i16 z, u8 height, u8 heading, i16 prediction.</summary>
    public static byte[] BuildReport(int entityId, short x, short z, byte heading, short prediction)
    {
        if ((entityId & unchecked((int)0xFF000000)) != 0x01000000 || (entityId & 0xFFFFFF) == 0)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        if (prediction < 0)
            throw new ArgumentOutOfRangeException(nameof(prediction));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(0x680E);
        writer.WriteInt32(entityId);
        writer.WriteInt16(x);
        writer.WriteInt16(z);
        writer.WriteByte(GroundSnapHeight);
        writer.WriteByte(heading);
        writer.WriteInt16(prediction);
        return writer.ToArray();
    }

    /// <summary>Report for one tick, or null when nothing needs to be sent.</summary>
    public static byte[]? ReportAt(PedestrianRoute route, long elapsed, bool first = false)
    {
        var pose = Pose(route, elapsed);
        if (!pose.Walking) return null;
        var closing = 3.0 * route.Speed;
        if (pose.Remaining < closing)
        {
            var previous = Pose(route, Math.Max(0, elapsed - ReportIntervalMilliseconds));
            if (!first && previous.Walking && previous.ToX == pose.ToX && previous.ToZ == pose.ToZ && previous.Remaining < closing)
                return null;
            var length = route.Length;
            var ux = (pose.ToX - pose.FromX) / length;
            var uz = (pose.ToZ - pose.FromZ) / length;
            var lead = 2.0 * route.Speed;
            return BuildReport(route.EntityId, (short)Math.Round(pose.ToX - ux * lead), (short)Math.Round(pose.ToZ - uz * lead),
                pose.Heading, (short)route.Speed);
        }
        return BuildReport(route.EntityId, (short)Math.Round(pose.X), (short)Math.Round(pose.Z), pose.Heading, (short)route.Speed);
    }

    /// <summary>0310 for a pedestrian: its pose now, snapped to the ground.</summary>
    public static SceneSpawn PositionAt(PedestrianRoute route, long now)
    {
        var pose = PoseAt(route, now);
        return new SceneSpawn((short)Math.Round(pose.X), (short)Math.Round(pose.Z), GroundSnapHeight, pose.Heading);
    }

    /// <summary>Starts (or keeps) the walk reports of the current scene after a pedestrian was hydrated.</summary>
    public static IReadOnlyList<GameOutboundFrame> Hydrated(GameSessionContext session, WorldSnapshot world, int sceneKey, long now)
    {
        if (!ForScene(sceneKey).Any()) return [];
        if (States.TryGetValue(session, out var state) && state.Scene == sceneKey && ReferenceEquals(state.World, world) &&
            state.Account == session.AccountId && state.Character == session.CharacterId &&
            !state.Restart && !state.Cancellation.IsCancellationRequested && state.ScheduledUntil > now)
            return [];
        Stop(session);
        state = new WalkState
        {
            World = world, Account = session.AccountId, Character = session.CharacterId, Scene = sceneKey,
            NextTick = now + FirstReportDelayMilliseconds, ScheduledUntil = now,
        };
        States.AddOrUpdate(session, state);
        ConsoleLog.Info($"Game[{session.ConnectionId}] town pedestrians walking in 0x{sceneKey:X8}.");
        return Schedule(session, state, now);
    }

    /// <summary>Extends a running schedule when its horizon runs short; called on routine client packets.</summary>
    public static IReadOnlyList<GameOutboundFrame> Continue(GameSessionContext session, long now)
    {
        if (!States.TryGetValue(session, out var state)) return [];
        if (session.CurrentSceneKey != state.Scene || session.AccountId != state.Account || session.CharacterId != state.Character)
        {
            Stop(session);
            return [];
        }
        if (session.PendingSceneKey != 0) return [];
        if (state.Restart)
        {
            state.Restart = false;
            state.Cancellation = new CancellationTokenSource();
            state.NextTick = now + FirstReportDelayMilliseconds;
            state.ScheduledUntil = now;
            state.Fresh = true;
            return Schedule(session, state, now);
        }
        return state.ScheduledUntil - now < RearmBelowMilliseconds ? Schedule(session, state, now) : [];
    }

    /// <summary>A new 030A for the same scene cancels pending reports; the next routine packet restarts them.</summary>
    public static void Resynchronized(GameSessionContext session, int sceneKey)
    {
        if (!States.TryGetValue(session, out var state)) return;
        state.Cancellation.Cancel();
        if (state.Scene == sceneKey) state.Restart = true;
        else Stop(session);
    }

    public static void Stop(GameSessionContext session)
    {
        if (!States.TryGetValue(session, out var state)) return;
        state.Cancellation.Cancel();
        States.Remove(session);
    }

    private static IReadOnlyList<GameOutboundFrame> Schedule(GameSessionContext session, WalkState state, long now)
    {
        var frames = new List<GameOutboundFrame>();
        var until = now + HorizonMilliseconds;
        var token = state.Cancellation.Token;
        var tick = Math.Max(state.NextTick, now + FirstReportDelayMilliseconds);
        for (; tick <= until; tick += ReportIntervalMilliseconds)
        {
            var first = state.Fresh;
            state.Fresh = false;
            var elapsed = tick - Epoch;
            var packets = ForScene(state.Scene)
                .Select(route => ReportAt(route, elapsed, first))
                .OfType<byte[]>()
                .ToArray();
            if (packets.Length == 0) continue;
            var entities = ForScene(state.Scene).Select(route => route.EntityId).ToArray();
            frames.Add(GameOutboundFrame.Delayed(TimeSpan.FromMilliseconds(tick - now), packets) with
            {
                CanSend = () => !token.IsCancellationRequested && session.CurrentSceneKey == state.Scene &&
                    session.PendingSceneKey == 0 && session.AccountId == state.Account &&
                    session.CharacterId == state.Character && !entities.Any(entity => CityNpcPopulation.IsTalkingTo(session, entity)),
                Cancellation = token,
            });
        }
        state.NextTick = tick;
        state.ScheduledUntil = until;
        return frames;
    }
}
