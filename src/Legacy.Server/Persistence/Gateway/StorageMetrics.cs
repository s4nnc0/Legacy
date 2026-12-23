using System.Globalization;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Persistence.Gateway;

internal sealed class StorageMetrics
{
    private long _evictions;
    private long _bypassReads;
    private string? _last;

    public long Evictions => Interlocked.Read(ref _evictions);

    /// <summary>Character reads answered by the storage itself because another session held the single-writer lock.</summary>
    public long BypassReads => Interlocked.Read(ref _bypassReads);

    public void Evicted(int count = 1) => Interlocked.Add(ref _evictions, count);

    public void BypassRead() => Interlocked.Increment(ref _bypassReads);

    /// <summary>The line for the current numbers (ASCII; the hit share is of hits and misses).</summary>
    public string Line(CharacterRecordCache? records, SingleWriterLock? writer, bool bypassing, StorageBreaker? breaker = null,
        string queue = "")
    {
        var tail = (breaker is null ? "" : $"; {breaker.State}") + queue;
        if (records is null)
            return queue.Length == 0
                ? $"Storage: no read model, {(breaker is null ? "no breaker (JSON)" : breaker.State)}."
                : $"Storage: no read model, {(breaker is null ? "no breaker" : breaker.State)}{queue}.";
        var hits = records.Hits;
        var misses = records.Misses;
        var share = hits + misses == 0 ? "-" : (100.0 * hits / (hits + misses)).ToString("0.0", CultureInfo.InvariantCulture) + " %";
        var state = writer is null
            ? "no writer lock (JSON: one process per state file)"
            : bypassing
                ? $"writer lock LOST on {writer.Place}: reads go to the database"
                : writer.State == SingleWriterState.Unanswered
                    ? $"writer lock unconfirmed on {writer.Place}: the database did not answer the last check"
                    : $"writer lock held on {writer.Place}";
        return string.Create(CultureInfo.InvariantCulture,
            $"Storage: cache hit {hits} miss {misses} ({share} hit) stale {records.Stale} waited {records.Waits} " +
            $"evict {Evictions} size {records.Count} full {records.Bypasses} bypass {BypassReads}; {state}{tail}.");
    }

    /// <summary>Writes the line when it differs from the last one written; returns whether it did.</summary>
    public bool Report(CharacterRecordCache? records, SingleWriterLock? writer, bool bypassing, StorageBreaker? breaker = null,
        string queue = "")
    {
        var line = Line(records, writer, bypassing, breaker, queue);
        if (line == _last)
            return false;
        _last = line;
        ConsoleLog.Info(line);
        return true;
    }
}
