using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>A bounded queue with its own dedicated background thread.</summary>
internal sealed class LinkWorkQueue<T> : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<T> _items;
    private readonly Action<T> _work;
    private readonly Action? _periodic;
    private readonly long _periodMs;
    private readonly FaultLineBudget _faultLines = new(1, TimeSpan.FromSeconds(1));
    private readonly Thread _thread;
    private long _nextPeriodic;
    private bool _stopping;
    private long _done;
    private long _refused;

    public LinkWorkQueue(string name, int capacity, Action<T> work, TimeSpan? period = null, Action? periodic = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentNullException.ThrowIfNull(work);
        Name = name;
        Capacity = capacity;
        _items = new Queue<T>(Math.Min(capacity, 64));
        _work = work;
        _periodic = periodic;
        _periodMs = (long)Math.Max(1, (period ?? TimeSpan.FromSeconds(1)).TotalMilliseconds);
        _nextPeriodic = Environment.TickCount64 + _periodMs;
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public string Name { get; }
    public int Capacity { get; }

    public int Count { get { lock (_gate) return _items.Count; } }

    /// <summary>Items run to the end (with or without a fault).</summary>
    public long Done => Interlocked.Read(ref _done);

    /// <summary>Items refused because the queue was full or stopping.</summary>
    public long Refused { get { lock (_gate) return _refused; } }

    /// <summary>Items (and periodic runs) that threw.</summary>
    public long Faults => _faultLines.Faults;

    internal Thread Thread => _thread;

    /// <summary>Adds the item unless the queue is full or stopping; never waits.</summary>
    public bool TryWrite(T item)
    {
        lock (_gate)
        {
            if (_stopping || _items.Count >= Capacity)
            {
                _refused++;
                return false;
            }
            _items.Enqueue(item);
            Monitor.Pulse(_gate);
            return true;
        }
    }

    /// <summary>
    /// Takes no new item, runs the ones already queued and ends the thread; waits at most <paramref name="limit"/> for it.
    /// </summary>
    public bool Stop(TimeSpan limit)
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }
        return Thread.CurrentThread == _thread || _thread.Join(limit);
    }

    public void Dispose() => Stop(TimeSpan.FromSeconds(2));

    private void Run()
    {
        try
        {
            while (Take(out var item, out var periodic))
            {
                if (periodic)
                    RunPeriodic();
                else
                {
                    RunOne(item);
                    if (_periodic is not null && Environment.TickCount64 >= Volatile.Read(ref _nextPeriodic))
                        RunPeriodic();
                }
            }
        }
        catch (Exception exception)
        {
            lock (_gate)
                _stopping = true;
            ConsoleLog.Error($"{Name}: the thread ended on {LinkLines.Describe(exception)}; its queue takes no more items.");
        }
    }

    /// <summary>The next item; false when stopping and empty; <paramref name="periodic"/> when the period is due instead.</summary>
    private bool Take(out T item, out bool periodic)
    {
        lock (_gate)
        {
            while (_items.Count == 0)
            {
                if (_stopping)
                {
                    item = default!;
                    periodic = false;
                    return false;
                }
                var wait = _periodic is null ? Timeout.Infinite
                    : (int)Math.Clamp(Volatile.Read(ref _nextPeriodic) - Environment.TickCount64, 0, int.MaxValue);
                if (wait == 0 || !Monitor.Wait(_gate, wait))
                {
                    if (_items.Count == 0 && !_stopping && _periodic is not null)
                    {
                        item = default!;
                        periodic = true;
                        return true;
                    }
                }
            }
            item = _items.Dequeue();
            periodic = false;
            return true;
        }
    }

    private void RunOne(T item)
    {
        try
        {
            _work(item);
        }
        catch (Exception exception)
        {
            if (_faultLines.Admit($"{Name}: an item failed ({LinkLines.Describe(exception)}); the queue goes on.") is { } line)
                ConsoleLog.Warning(line);
        }
        finally
        {
            Interlocked.Increment(ref _done);
        }
    }

    private void RunPeriodic()
    {
        Volatile.Write(ref _nextPeriodic, Environment.TickCount64 + _periodMs);
        try
        {
            _periodic?.Invoke();
        }
        catch (Exception exception)
        {
            if (_faultLines.Admit($"{Name}: the periodic check failed ({LinkLines.Describe(exception)}); it runs again.") is { } line)
                ConsoleLog.Warning(line);
        }
    }
}
