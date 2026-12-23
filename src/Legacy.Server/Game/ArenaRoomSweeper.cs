using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class ArenaRoomSweeper
{
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    private static readonly object StartGate = new();
    private static Timer? _timer;
    private static IGameRepository? _repository;
    private static volatile bool _started;
    private static int _sweeping;

    /// <summary>Starts the sweep once under Push; any other call returns at once.</summary>
    public static void Start(IGameRepository repository)
    {
        if (_started || (ArenaRoomRegistry.RoomLeave != RoomLeaveTestingRule.Push && !ArenaRoomRegistry.TimedPreparation)) return;
        ArgumentNullException.ThrowIfNull(repository);
        lock (StartGate)
        {
            if (_started) return;
            _repository = repository;
            _timer = new Timer(static _ => Tick(), null, Period, Period);
            _started = true;
        }
    }

    /// <summary>Hook: stops the timer so a later Start takes a new storage.</summary>
    internal static void Stop()
    {
        lock (StartGate)
        {
            _timer?.Dispose();
            _timer = null;
            _repository = null;
            _started = false;
        }
    }

    internal static bool Running => _started;

    internal static Action? BeforeTickHook { get; set; }

    private static void Tick()
    {
        if (_repository is not { } repository || Interlocked.Exchange(ref _sweeping, 1) != 0) return;
        try
        {
            BeforeTickHook?.Invoke();
            Sweep(repository);
        }
        catch (Exception exception)
        {
            LastChance.Warning($"Game: Arena room sweep failed: {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref _sweeping, 0);
        }
    }

    /// <summary>One sweep: the number of rooms whose players were told.</summary>
    internal static int Sweep(IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var rooms = ArenaRoomRegistry.SweepDepartures();
        foreach (var room in rooms)
            ArenaProtocol.PushDepartureOrCountdown(room, repository);
        foreach (var room in ArenaRoomRegistry.ExpiredPreparationRooms())
            ArenaProtocol.StartExpiredPreparation(room, repository);
        return rooms.Count;
    }
}
