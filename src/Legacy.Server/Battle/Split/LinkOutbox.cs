namespace Legacy.Server.Battle.Split;

/// <summary>What confirms an outbox message: an Ack, the answer Retired, or both Armed and Durable.</summary>
[Flags]
public enum LinkConfirm
{
    None = 0,
    Ack = 1,
    Retired = 2,
    Armed = 4,
    Durable = 8,
}

/// <summary>The fate of a message given to the outbox.</summary>
public enum LinkEnqueue
{
    /// <summary>Kept in memory; sent now when the link is up, and again until it is confirmed.</summary>
    Queued,

    /// <summary>The same type and key is already waiting; the message is not kept twice.</summary>
    Duplicate,

    /// <summary>
    /// A result with the outbox full: kept in memory above the limit (sent as it is, with its arming) and written to the spill.
    /// </summary>
    Overflow,

    /// <summary>Not a result, and the outbox is full: dropped and counted (a result is never dropped).</summary>
    Dropped,
}

/// <summary>One message waiting for its confirmation.</summary>
internal sealed class LinkOutboxEntry
{
    public required LinkType Type { get; init; }
    public required string Key { get; init; }

    /// <summary>The JSON sent while the process lives.</summary>
    public required byte[] Payload { get; init; }

    /// <summary>The JSON written to the spill file and sent after a restart (a result without its arming).</summary>
    public byte[]? ReplayPayload { get; init; }

    public bool IsResult { get; init; }

    /// <summary>The storage the result belongs to: it is sent only to a town with this storage.</summary>
    public Guid? StorageIdentity { get; init; }

    public LinkConfirm Required { get; init; } = LinkConfirm.Ack;
    public LinkConfirm Received { get; set; }
    public long CreatedAt { get; init; }
    public long AtUnixMs { get; init; }

    /// <summary>The end of its life (Environment.TickCount64), or long.MaxValue.</summary>
    public long ExpiresAt { get; init; } = long.MaxValue;

    public long NextDue { get; set; }
    public int Attempts { get; set; }

    /// <summary>Given to the spill thread (written there, or about to be).</summary>
    public bool SpillQueued { get; set; }

    /// <summary>Read back from the spill file (the replay payload is the payload).</summary>
    public bool FromSpill { get; init; }

    public long Bytes => Payload.Length + (ReplayPayload?.Length ?? 0) + Key.Length * 2 + 96;
}

/// <summary>The at-least-once messages of one side of the link, by (type, key), bounded by count and bytes.</summary>
internal sealed class LinkOutbox(int limit, long bytes, int resendMs, int resendMaxMs, Func<long> clock)
{
    private readonly object _gate = new();
    private readonly Dictionary<(LinkType, string), LinkOutboxEntry> _entries = [];
    private long _bytes;
    private long _resent;
    private long _expired;

    public int Limit => limit;
    public long ByteLimit => bytes;

    public int Count { get { lock (_gate) return _entries.Count; } }
    public long Bytes { get { lock (_gate) return _bytes; } }
    public long Resent { get { lock (_gate) return _resent; } }
    public long Expired { get { lock (_gate) return _expired; } }

    /// <summary>Half the count or half the bytes taken: the Battle process takes no new match.</summary>
    public bool HalfFull { get { lock (_gate) return _entries.Count * 2 >= limit || _bytes * 2 >= bytes; } }

    public bool Contains(LinkType type, string key)
    {
        lock (_gate)
            return _entries.ContainsKey((type, key));
    }

    /// <summary>Whether this very entry still waits (it was not confirmed, settled or replaced meanwhile).</summary>
    public bool Holds(LinkOutboxEntry entry)
    {
        lock (_gate)
            return _entries.TryGetValue((entry.Type, entry.Key), out var kept) && ReferenceEquals(kept, entry);
    }

    /// <summary>Adds the entry unless its key is there or (with <paramref name="beyondLimit"/> false) the outbox is full.</summary>
    public LinkEnqueue TryAdd(LinkOutboxEntry entry, bool beyondLimit = false)
    {
        lock (_gate)
        {
            if (_entries.ContainsKey((entry.Type, entry.Key)))
                return LinkEnqueue.Duplicate;
            if (!beyondLimit && (_entries.Count >= limit || _bytes + entry.Bytes > bytes))
                return LinkEnqueue.Dropped;
            entry.NextDue = clock();
            _entries[(entry.Type, entry.Key)] = entry;
            _bytes += entry.Bytes;
            return beyondLimit && (_entries.Count > limit || _bytes > bytes) ? LinkEnqueue.Overflow : LinkEnqueue.Queued;
        }
    }

    /// <summary>Notes one confirmation; returns the entry when that made it complete (it left the outbox).</summary>
    public LinkOutboxEntry? Confirm(LinkType type, string key, LinkConfirm part)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue((type, key), out var entry))
                return null;
            entry.Received |= part;
            if ((entry.Received & entry.Required) != entry.Required)
                return null;
            _entries.Remove((type, key));
            _bytes -= entry.Bytes;
            return entry;
        }
    }

    /// <summary>Takes the entry out whatever it still waits for (the peer refused it for good).</summary>
    public LinkOutboxEntry? Remove(LinkType type, string key)
    {
        lock (_gate)
        {
            if (!_entries.Remove((type, key), out var entry))
                return null;
            _bytes -= entry.Bytes;
            return entry;
        }
    }

    /// <summary>Every entry is due now (a new link).</summary>
    public void MakeAllDue()
    {
        var now = clock();
        lock (_gate)
            foreach (var entry in _entries.Values)
                entry.NextDue = now;
    }

    /// <summary>Up to <paramref name="max"/> entries due now, oldest first, each moved to its next resend time.</summary>
    public List<LinkOutboxEntry> TakeDue(Guid? storage, int max, List<LinkOutboxEntry> expired)
    {
        var now = clock();
        var due = new List<LinkOutboxEntry>();
        lock (_gate)
        {
            List<(LinkType, string)>? gone = null;
            foreach (var (key, entry) in _entries)
            {
                if (entry.ExpiresAt <= now)
                {
                    (gone ??= []).Add(key);
                    continue;
                }
                if (entry.NextDue > now || (entry.IsResult && entry.StorageIdentity != storage))
                    continue;
                due.Add(entry);
            }
            if (gone is not null)
                foreach (var key in gone)
                    if (_entries.Remove(key, out var entry))
                    {
                        _bytes -= entry.Bytes;
                        _expired++;
                        expired.Add(entry);
                    }
            due.Sort(static (left, right) => left.CreatedAt.CompareTo(right.CreatedAt));
            if (due.Count > max)
                due.RemoveRange(max, due.Count - max);
            foreach (var entry in due)
            {
                if (entry.Attempts > 0)
                    _resent++;
                var wait = (long)resendMs << Math.Min(entry.Attempts, 16);
                entry.NextDue = now + Math.Min(wait, resendMaxMs);
                entry.Attempts++;
            }
        }
        return due;
    }

    public List<LinkOutboxEntry> TakeUnspilledResults(long age)
    {
        var now = clock();
        lock (_gate)
        {
            var taken = _entries.Values.Where(entry => entry.IsResult && !entry.SpillQueued && now - entry.CreatedAt >= age).ToList();
            foreach (var entry in taken)
                entry.SpillQueued = true;
            return taken;
        }
    }

    /// <summary>Marks one entry as given to the spill; false when it already was or when it no longer waits.</summary>
    public bool MarkSpill(LinkOutboxEntry entry)
    {
        lock (_gate)
        {
            if (entry.SpillQueued || !_entries.TryGetValue((entry.Type, entry.Key), out var kept) || !ReferenceEquals(kept, entry))
                return false;
            entry.SpillQueued = true;
            return true;
        }
    }

    public void UnmarkSpill(LinkOutboxEntry entry)
    {
        lock (_gate)
            entry.SpillQueued = false;
    }

    public List<LinkOutboxEntry> Snapshot()
    {
        lock (_gate)
            return [.. _entries.Values];
    }
}
