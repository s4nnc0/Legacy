namespace Legacy.Server.Diagnostics;

/// <summary>The lines of caught faults of one kind: every fault is counted.</summary>
public sealed class FaultLineBudget(int lines, TimeSpan window)
{
    private readonly object _gate = new();
    private readonly long _window = (long)window.TotalMilliseconds;
    private long _windowStart = long.MinValue;
    private int _written;
    private long _skipped;
    private long _faults;

    /// <summary>The clock in milliseconds.</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>Every fault counted since the start.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    public long Skipped { get { lock (_gate) return _skipped; } }

    /// <summary>
    /// Counts one fault; returns the line to write (with the count of the lines left out before it), or null when this window's lines are
    /// spent.
    /// </summary>
    public string? Admit(string line)
    {
        Interlocked.Increment(ref _faults);
        var now = Clock();
        long skipped;
        lock (_gate)
        {
            if (_windowStart == long.MinValue || now - _windowStart >= _window)
            {
                _windowStart = now;
                _written = 0;
            }
            if (_written >= lines)
            {
                _skipped++;
                return null;
            }
            _written++;
            skipped = _skipped;
            _skipped = 0;
        }
        return skipped == 0 ? line : $"{line} ({skipped} line(s) of this kind left out before it)";
    }
}
