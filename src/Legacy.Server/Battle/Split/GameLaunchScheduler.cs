using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The town's launch threads under battleProcess: separate: two dedicated threads ("launch scheduler") run each item at its due tick,
/// earliest first.
/// </summary>
internal sealed class GameLaunchScheduler : IDisposable
{
    public const int Threads = 2;
    public const int LaunchCapacity = 64;
    public const int TimerCapacity = 256;

    private readonly object _gate = new();
    private readonly PriorityQueue<Item, (long Due, long Order)> _queue = new();
    private readonly FaultLineBudget _faultLines = new(1, TimeSpan.FromSeconds(1));
    private readonly Thread[] _threads;
    private long _order;
    private int _launches, _timers;
    private long _refused, _done;
    private bool _stopping;

    private static int _started;

    private sealed record Item(Action Work, bool Launch);

    public GameLaunchScheduler()
    {
        Interlocked.Increment(ref _started);
        _threads = new Thread[Threads];
        for (var index = 0; index < Threads; index++)
        {
            _threads[index] = new Thread(Run) { IsBackground = true, Name = "launch scheduler" };
            _threads[index].Start();
        }
    }

    /// <summary>Schedulers made in this process (none under inProcess).</summary>
    internal static int Started => Volatile.Read(ref _started);

    /// <summary>Items refused because their part of the queue was full (or the threads stop).</summary>
    public long Refused { get { lock (_gate) return _refused; } }

    /// <summary>Items run to their end (with or without a fault).</summary>
    public long Done => Interlocked.Read(ref _done);

    /// <summary>Items that threw.</summary>
    public long Faults => _faultLines.Faults;

    public int Waiting { get { lock (_gate) return _queue.Count; } }

    /// <summary>The queue's lock.</summary>
    internal object Gate => _gate;

    public bool TrySchedule(long dueTick, Action work, bool launch)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            if (_stopping || (launch ? _launches >= LaunchCapacity : _timers >= TimerCapacity))
            {
                _refused++;
                return false;
            }
            if (launch)
                _launches++;
            else
                _timers++;
            _queue.Enqueue(new Item(work, launch), (dueTick, _order++));
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    private void Run()
    {
        while (true)
        {
            Item item;
            lock (_gate)
            {
                while (true)
                {
                    if (_stopping)
                        return;
                    var now = Environment.TickCount64;
                    if (_queue.TryPeek(out var next, out var at) && at.Due <= now)
                    {
                        _queue.Dequeue();
                        item = next;
                        if (item.Launch)
                            _launches--;
                        else
                            _timers--;
                        break;
                    }
                    var wait = _queue.Count == 0 ? 1000 : (int)Math.Clamp(at.Due - now, 1, 1000);
                    Monitor.Wait(_gate, wait);
                }
            }
            try
            {
                item.Work();
            }
            catch (Exception exception)
            {
                try
                {
                    if (_faultLines.Admit($"Battle process (town): a launch thread item failed ({LinkLines.Describe(exception)}); the " +
                            "thread goes on.") is { } line)
                        ConsoleLog.Warning(line);
                }
                catch (Exception)
                {
                }
            }
            finally
            {
                Interlocked.Increment(ref _done);
            }
        }
    }

    /// <summary>Ends both threads; waiting items are dropped.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _stopping = true;
            _queue.Clear();
            _launches = _timers = 0;
            Monitor.PulseAll(_gate);
        }
        foreach (var thread in _threads)
            if (thread != Thread.CurrentThread)
                thread.Join(TimeSpan.FromSeconds(2));
    }
}
