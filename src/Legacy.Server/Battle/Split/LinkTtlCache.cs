namespace Legacy.Server.Battle.Split;

/// <summary>A bounded cache of answers by key, each kept for <c>ttl</c>.</summary>
internal sealed class LinkTtlCache<TKey, TValue> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, (TValue Value, long Expires, long Stamp)> _entries;
    private readonly Queue<(TKey Key, long Stamp)> _order = new();
    private readonly long _ttlMs;
    private long _stamp;
    private long _evicted;

    public LinkTtlCache(TimeSpan ttl, int capacity, Func<long>? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl));
        _ttlMs = (long)ttl.TotalMilliseconds;
        Capacity = capacity;
        _entries = new Dictionary<TKey, (TValue, long, long)>(Math.Min(capacity, 256));
        Clock = clock ?? (static () => Environment.TickCount64);
    }

    public int Capacity { get; }

    /// <summary>The clock in milliseconds.</summary>
    internal Func<long> Clock { get; set; }

    public int Count { get { lock (_gate) { Expire(Clock()); return _entries.Count; } } }

    /// <summary>Entries pushed out by the capacity before their time.</summary>
    public long Evicted { get { lock (_gate) return _evicted; } }

    public bool TryGet(TKey key, out TValue value)
    {
        var now = Clock();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.Expires > now)
            {
                value = entry.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    /// <summary>Keeps the answer for the key for the whole ttl from now.</summary>
    public void Set(TKey key, TValue value)
    {
        var now = Clock();
        lock (_gate)
            SetLocked(key, value, now);
    }

    /// <summary>The answer kept for the key, or the one <paramref name="make"/> gives.</summary>
    public TValue GetOrAdd(TKey key, Func<TKey, TValue> make)
    {
        ArgumentNullException.ThrowIfNull(make);
        if (TryGet(key, out var kept))
            return kept;
        var made = make(key);
        var now = Clock();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.Expires > now)
                return entry.Value;
            SetLocked(key, made, now);
            return made;
        }
    }

    private void SetLocked(TKey key, TValue value, long now)
    {
        Expire(now);
        if (!_entries.ContainsKey(key))
            while (_entries.Count >= Capacity && _order.TryDequeue(out var oldest))
                if (_entries.TryGetValue(oldest.Key, out var entry) && entry.Stamp == oldest.Stamp)
                {
                    _entries.Remove(oldest.Key);
                    _evicted++;
                }
        var stamp = ++_stamp;
        _entries[key] = (value, now + _ttlMs, stamp);
        _order.Enqueue((key, stamp));
        if (_order.Count > Capacity * 2)
            Rebuild();
    }

    public bool Remove(TKey key)
    {
        lock (_gate)
            return _entries.Remove(key);
    }

    private void Expire(long now)
    {
        while (_order.TryPeek(out var oldest))
        {
            if (!_entries.TryGetValue(oldest.Key, out var entry) || entry.Stamp != oldest.Stamp)
            {
                _order.Dequeue();
                continue;
            }
            if (entry.Expires > now)
                break;
            _entries.Remove(oldest.Key);
            _order.Dequeue();
        }
    }

    /// <summary>Drops the order records of keys set again, so the order queue stays within twice the capacity.</summary>
    private void Rebuild()
    {
        var live = _order.Where(item => _entries.TryGetValue(item.Key, out var entry) && entry.Stamp == item.Stamp).ToArray();
        _order.Clear();
        foreach (var item in live)
            _order.Enqueue(item);
    }
}
