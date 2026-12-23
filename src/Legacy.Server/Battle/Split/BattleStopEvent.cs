using System.Globalization;
using System.Runtime.Versioning;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The orderly stop of the Battle process on Windows, where a process without a console gets no SIGINT.</summary>
internal sealed class BattleStopEvent : IDisposable
{
    public const string Prefix = @"Local\Legacy-Stop-Battle-";

    /// <summary>The name of the thread that waits on the event.</summary>
    public const string ThreadName = "battle stop event";

    private static int _threadsStarted;

    private readonly EventWaitHandle _event;
    private readonly ManualResetEvent _quit = new(false);
    private readonly Thread _thread;
    private readonly Action _stop;
    private int _fired;
    private int _disposed;

    [SupportedOSPlatform("windows")]
    private BattleStopEvent(string name, Action stop)
    {
        Name = name;
        _stop = stop;
        _event = new EventWaitHandle(false, EventResetMode.ManualReset, name, out var created);
        if (!created)
        {
            Shared = true;
            _event.Reset();
        }
        _thread = new Thread(Watch) { IsBackground = true, Name = ThreadName };
        Interlocked.Increment(ref _threadsStarted);
        _thread.Start();
    }

    public string Name { get; }

    /// <summary>Whether another process held the event when it was made.</summary>
    public bool Shared { get; }

    /// <summary>Whether the event was set and the stop ran.</summary>
    public bool Fired => Volatile.Read(ref _fired) != 0;

    public static string EventName(int publicPort) => Prefix + publicPort.ToString(CultureInfo.InvariantCulture);

    [SupportedOSPlatform("windows")]
    public static BattleStopEvent Start(string name, Action stop)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(stop);
        return new BattleStopEvent(name, stop);
    }

    private void Watch()
    {
        try
        {
            if (WaitHandle.WaitAny([_event, _quit]) != 0)
                return;
            Interlocked.Exchange(ref _fired, 1);
            LastChance.GuardedLine(error: false, $"Battle process: the stop event {Name} is set: the Battle port closes, then the " +
                "link, whose results not confirmed by the town go to the spill; the process then ends (exit code 0).");
            _stop();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LastChance.GuardedLine(error: true, $"Battle process: the stop event's stop failed ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}).");
        }
    }

    /// <summary>The wait at the end for the event's thread; a stop still running on it then is left to the process's end.</summary>
    internal static TimeSpan JoinLimit { get; set; } = TimeSpan.FromSeconds(2);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        // A stop that hangs on the thread never holds the process's end; its handles then stay with the thread.
        if (_thread != Thread.CurrentThread && !_thread.Join(JoinLimit))
            return;
        _event.Dispose();
        _quit.Dispose();
    }
}
