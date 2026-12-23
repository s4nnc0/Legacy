using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>A storage that keeps a <see cref="CharacterRecordCache"/> of its own characters.</summary>
public interface ICharacterRecordCache
{
    /// <summary>
    /// What <see cref="IGameRepository.GetCharacter"/> returns, taken from the read model while its entry is current: never older than the
    /// last write of the character that has returned to its caller.
    /// </summary>
    Character? GetCachedCharacter(int accountId, int characterId);
}

/// <summary>
/// The character read model: one slot per character id, each holding the last character read from the storage together with the version it
/// was read under.
/// </summary>
public sealed class CharacterRecordCache
{
    public const int DefaultCapacity = 4096;
    public const int SweepEvery = 1024;
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultIdle = TimeSpan.FromSeconds(60);

    /// <summary>The value, the slot version it was read under, and the clock when its storage read started.</summary>
    private sealed record Entry(Character Value, long Version, long LoadedAt);

    private sealed class Slot(long version, long now)
    {
        public long Version = version;
        public Entry? Current;
        public long LastRead = now;

        /// <summary>The storage read running for this slot, null between reads.</summary>
        public Flight? Pending;

        /// <summary>1 while a warm read of this slot waits in <see cref="CharacterRecordWarmer"/>'s queue.</summary>
        public int WarmQueued;
    }

    /// <summary>One storage read of a character, for one account, started under one slot version; its waiters share its answer.</summary>
    private sealed class Flight(int accountId, long version)
    {
        private readonly object _gate = new();
        private Character? _value;
        private ExceptionDispatchInfo? _error;
        private volatile bool _done;

        public int AccountId { get; } = accountId;

        /// <summary>The slot version read before the storage read started.</summary>
        public long Version { get; } = version;

        public bool Done => _done;

        public void Complete(Character? value, ExceptionDispatchInfo? error)
        {
            lock (_gate)
            {
                _value = value;
                _error = error;
                _done = true;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>The flight's answer, or its exception thrown again.</summary>
        public Character? Wait()
        {
            if (!_done)
                lock (_gate)
                    while (!_done)
                        Monitor.Wait(_gate);
            _error?.Throw();
            return _value;
        }
    }

    /// <summary>The process-wide version counter shared by every cache.</summary>
    private static long _versions;

    private readonly ConcurrentDictionary<int, Slot> _slots = new();
    private readonly Func<int, int, Character?> _load;
    private readonly Func<long> _clock;
    private readonly long _maxAge;
    private readonly long _idle;
    private readonly long _keepWarm;
    private readonly long _margin;
    private int _count;
    private int _inserts;
    private int _sweeping;
    private int _warmRegistered;
    private long _hits, _misses, _stale, _waits, _bypasses, _warms;

    public static bool Warming
    {
        get => Volatile.Read(ref _warming);
        set => Volatile.Write(ref _warming, value);
    }

    private static bool _warming;

    public CharacterRecordCache(Func<int, int, Character?> load, int capacity = DefaultCapacity, TimeSpan? maxAge = null,
        TimeSpan? idle = null, Func<long>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _load = load;
        Capacity = capacity;
        MaxAge = maxAge ?? DefaultMaxAge;
        Idle = idle ?? DefaultIdle;
        _maxAge = (long)MaxAge.TotalMilliseconds;
        _idle = (long)Idle.TotalMilliseconds;
        _keepWarm = (long)CharacterRecordWarmer.KeepWarm.TotalMilliseconds;
        _margin = (long)CharacterRecordWarmer.Margin.TotalMilliseconds;
        _clock = clock ?? (static () => Environment.TickCount64);
    }

    public int Capacity { get; }
    public TimeSpan MaxAge { get; }
    public TimeSpan Idle { get; }

    /// <summary>Slots in the dictionary (reserved ones included); never above <see cref="Capacity"/>.</summary>
    public int Count => Volatile.Read(ref _count);

    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>Storage reads whose result was not kept because a write bumped the version while they ran.</summary>
    public long Stale => Interlocked.Read(ref _stale);

    /// <summary>Requests that waited for another request's storage read of the same character.</summary>
    public long Waits => Interlocked.Read(ref _waits);

    /// <summary>Requests read from the storage without a slot because the dictionary was full.</summary>
    public long Bypasses => Interlocked.Read(ref _bypasses);

    /// <summary>Storage reads made by <see cref="CharacterRecordWarmer"/> for this read model (none outside CachedWarm).</summary>
    public long Warms => Interlocked.Read(ref _warms);

    /// <summary>Called on the bumping thread after a slot's version changed.</summary>
    internal Action<int>? BumpProbe { get; set; }

    internal Action? BeforeJoin { get; set; }

    public Character? Get(int accountId, int characterId)
    {
        if (characterId <= 0)
            return _load(accountId, characterId);
        var now = _clock();
        var slot = Acquire(characterId, now);
        if (slot is null)
        {
            Interlocked.Increment(ref _bypasses);
            return _load(accountId, characterId);
        }
        Volatile.Write(ref slot.LastRead, now);
        if (Warming && Volatile.Read(ref _warmRegistered) == 0 && Interlocked.Exchange(ref _warmRegistered, 1) == 0)
            RegisterForWarm();
        if (TryHit(slot, accountId, now, out var hit))
            return hit;
        var again = false;
        while (true)
        {
            var pending = Volatile.Read(ref slot.Pending);
            // Joining is safe only while no write raised the version since the flight read it.
            if (pending is { Done: false } && pending.AccountId == accountId && pending.Version == Volatile.Read(ref slot.Version))
            {
                BeforeJoin?.Invoke();
                Interlocked.Increment(ref _waits);
                var joined = Diagnostics.LockProbe.Stamp();
                Character? answer;
                try
                {
                    answer = pending.Wait();
                }
                finally
                {
                    // A flight that failed is timed too: during an outage those waits are the ones that matter.
                    Diagnostics.LockProbe.Timed(Diagnostics.LockProbe.Site.Flight, joined);
                }
                if (again || Volatile.Read(ref slot.Version) == pending.Version)
                    return answer;
                again = true;
                continue;
            }
            if (TryHit(slot, accountId, _clock(), out hit))
                return hit;
            // The version before the storage read: a write that commits after this line bumps past it.
            var mine = new Flight(accountId, Volatile.Read(ref slot.Version));
            if (Interlocked.CompareExchange(ref slot.Pending, mine, pending) == pending)
                return Lead(slot, mine, characterId);
        }
    }

    /// <summary>The flight's storage read: publishes a value read under a version no write has raised, then wakes the waiters.</summary>
    private Character? Lead(Slot slot, Flight flight, int characterId, bool warm = false)
    {
        if (warm)
        {
            Interlocked.Increment(ref _warms);
            Diagnostics.LockProbe.Count(Diagnostics.LockProbe.Tally.RecordWarms);
        }
        else
        {
            Interlocked.Increment(ref _misses);
            Diagnostics.LockProbe.Count(Diagnostics.LockProbe.Tally.RecordMisses);
        }
        var loadedAt = _clock();
        var started = warm ? 0 : Diagnostics.LockProbe.Stamp();
        Character? value = null;
        ExceptionDispatchInfo? error = null;
        try
        {
            value = _load(flight.AccountId, characterId);
            Diagnostics.LockProbe.Timed(Diagnostics.LockProbe.Site.Read, started);
            if (value is not null)
            {
                if (Volatile.Read(ref slot.Version) == flight.Version)
                    Volatile.Write(ref slot.Current, new Entry(value, flight.Version, loadedAt));
                else
                {
                    Interlocked.Increment(ref _stale);
                    Diagnostics.LockProbe.Count(Diagnostics.LockProbe.Tally.RecordStale);
                }
            }
            return value;
        }
        catch (Exception exception)
        {
            // A read that fails (a storage outage) is timed too: its wait is what the request and its joiners spent.
            Diagnostics.LockProbe.Timed(Diagnostics.LockProbe.Site.Read, started);
            error = ExceptionDispatchInfo.Capture(exception);
            throw;
        }
        finally
        {
            flight.Complete(value, error);
            Interlocked.CompareExchange(ref slot.Pending, null, flight);
        }
    }

    private bool TryHit(Slot slot, int accountId, long now, out Character? value)
    {
        var version = Volatile.Read(ref slot.Version);
        var entry = Volatile.Read(ref slot.Current);
        if (entry is not null && entry.Version == version && entry.Value.AccountId == accountId &&
            now - entry.LoadedAt < _maxAge)
        {
            Interlocked.Increment(ref _hits);
            Diagnostics.LockProbe.Count(Diagnostics.LockProbe.Tally.RecordHits);
            value = entry.Value;
            return true;
        }
        value = null;
        return false;
    }

    /// <summary>Raises the version of the character's slot, if it has one.</summary>
    public void Bump(int characterId)
    {
        if (_slots.TryGetValue(characterId, out var slot))
            Bump(characterId, slot);
    }

    /// <summary>Raises the version of every slot (a write whose characters are not named one by one).</summary>
    public void BumpAll()
    {
        foreach (var pair in _slots)
            Bump(pair.Key, pair.Value);
    }

    private void Bump(int characterId, Slot slot)
    {
        while (true)
        {
            var current = Volatile.Read(ref slot.Version);
            var next = Interlocked.Increment(ref _versions);
            if (Interlocked.CompareExchange(ref slot.Version, next, current) == current)
                break;
        }
        BumpProbe?.Invoke(characterId);
        // Queued only (never throws to the writer); the read runs on the warmer's thread, after this write's commit.
        if (Warming)
            QueueWarm(characterId, slot, _clock());
    }

    /// <summary>
    /// Queues a warm read of the slot when its entry is known (so is its account) and it was read within
    /// <see cref="CharacterRecordWarmer.KeepWarm"/>; at most one queued read per slot.
    /// </summary>
    private bool QueueWarm(int characterId, Slot slot, long now)
    {
        if (Volatile.Read(ref slot.Current) is null || now - Volatile.Read(ref slot.LastRead) >= _keepWarm)
            return false;
        if (Interlocked.CompareExchange(ref slot.WarmQueued, 1, 0) != 0)
            return false;
        try
        {
            if (CharacterRecordWarmer.TryQueue(this, characterId))
                return true;
        }
        catch (Exception exception)
        {
            // A bump follows a commit: whatever the queue does, the writer gets its answer; the fault is counted and reported.
            CharacterRecordWarmer.Failed(exception);
        }
        Volatile.Write(ref slot.WarmQueued, 0);
        return false;
    }

    /// <summary>The first read under Warming registers this read model for the scan; a fault is counted, never the request's.</summary>
    private void RegisterForWarm()
    {
        try
        {
            CharacterRecordWarmer.Register(this);
        }
        catch (Exception exception)
        {
            CharacterRecordWarmer.Failed(exception);
        }
    }

    internal int ScanForWarm()
    {
        var now = _clock();
        var queued = 0;
        foreach (var pair in _slots)
        {
            var slot = pair.Value;
            var entry = Volatile.Read(ref slot.Current);
            if (entry is null || now - Volatile.Read(ref slot.LastRead) >= _keepWarm || !NeedsWarm(slot, entry, now))
                continue;
            if (QueueWarm(pair.Key, slot, now))
                queued++;
        }
        return queued;
    }

    /// <summary>A queued warm read that is not made (the rule went back): the slot may be queued again.</summary>
    internal void ForgetWarm(int characterId)
    {
        if (_slots.TryGetValue(characterId, out var slot))
            Volatile.Write(ref slot.WarmQueued, 0);
    }

    private bool NeedsWarm(Slot slot, Entry entry, long now) =>
        entry.Version != Volatile.Read(ref slot.Version) || now - entry.LoadedAt >= _maxAge - _margin;

    /// <summary>The warm read of a queued slot, on the warmer's thread.</summary>
    internal bool Warm(int characterId)
    {
        if (!_slots.TryGetValue(characterId, out var slot))
            return false;
        Volatile.Write(ref slot.WarmQueued, 0);
        var entry = Volatile.Read(ref slot.Current);
        var now = _clock();
        if (entry is null || now - Volatile.Read(ref slot.LastRead) >= _keepWarm || !NeedsWarm(slot, entry, now))
            return false;
        var pending = Volatile.Read(ref slot.Pending);
        if (pending is { Done: false })
            return false;
        var mine = new Flight(entry.Value.AccountId, Volatile.Read(ref slot.Version));
        if (Interlocked.CompareExchange(ref slot.Pending, mine, pending) != pending)
            return false;
        Lead(slot, mine, characterId, warm: true);
        return true;
    }

    /// <summary>The slot's version, or null without a slot.</summary>
    internal long? VersionOf(int characterId) =>
        _slots.TryGetValue(characterId, out var slot) ? Volatile.Read(ref slot.Version) : null;

    private Slot? Acquire(int characterId, long now)
    {
        if (_slots.TryGetValue(characterId, out var slot))
            return slot;
        if (!Reserve())
            return null;
        var fresh = new Slot(Interlocked.Increment(ref _versions), now);
        slot = _slots.GetOrAdd(characterId, fresh);
        if (!ReferenceEquals(slot, fresh))
            Interlocked.Decrement(ref _count);
        else if (Interlocked.Increment(ref _inserts) % SweepEvery == 0)
            Sweep();
        return slot;
    }

    /// <summary>Counts a slot before it is added, so the dictionary never holds more than <see cref="Capacity"/>.</summary>
    private bool Reserve()
    {
        if (TryReserve())
            return true;
        Sweep();
        return TryReserve();
    }

    private bool TryReserve()
    {
        while (true)
        {
            var count = Volatile.Read(ref _count);
            if (count >= Capacity)
                return false;
            if (Interlocked.CompareExchange(ref _count, count + 1, count) == count)
                return true;
        }
    }

    internal void Sweep()
    {
        if (Interlocked.Exchange(ref _sweeping, 1) == 1)
            return;
        try
        {
            var now = _clock();
            // Under Warming a slot the warmer keeps warm (read within KeepWarm) stays; otherwise Idle.
            var idle = Warming ? Math.Max(_idle, _keepWarm) : _idle;
            foreach (var pair in _slots)
                if (now - Volatile.Read(ref pair.Value.LastRead) >= idle)
                    Remove(pair);
            if (Volatile.Read(ref _count) < Capacity)
                return;
            var target = Capacity - Math.Max(1, Capacity / 8);
            foreach (var pair in _slots.ToArray().OrderBy(pair => Volatile.Read(ref pair.Value.LastRead)))
            {
                if (Volatile.Read(ref _count) <= target)
                    break;
                Remove(pair);
            }
        }
        finally
        {
            Volatile.Write(ref _sweeping, 0);
        }
    }

    private void Remove(KeyValuePair<int, Slot> pair)
    {
        // Only this exact slot object; a removed slot is never added again.
        if (_slots.TryRemove(pair))
            Interlocked.Decrement(ref _count);
    }
}
