using System.Text.Json;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The results of the Battle process that the town has not confirmed, kept on disk so that a restart of the Battle process does not lose
/// them.
/// </summary>
internal sealed class LinkSpill : IDisposable
{
    public const string RejectedName = "battle-outbox-rejected.jsonl";
    public const string LockName = "battle-outbox.lock";
    private const string Header = "header", Result = "result", DoneKind = "done";

    private readonly string _directory;
    private readonly long _maxAgeMs;
    private readonly int _limit;
    private readonly long _byteLimit;
    private readonly Func<long> _wallClock;
    private readonly FileStream _lock;
    private readonly LinkWorkQueue<Action> _queue;

    // Owned by the spill thread.
    private readonly Dictionary<string, FileStream> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<(LinkType Type, string Key), long>> _index = new(StringComparer.Ordinal);

    private int _pending;
    private long _pendingBytes;
    private long _written;
    private long _rejected;
    private long _replayed;

    internal static Func<string, FileStream>? OpenHook { get; set; }

    /// <summary>
    /// Takes the directory (created if needed) for this process; a directory another Battle process holds throws an
    /// <see cref="IOException"/> naming it.
    /// </summary>
    public LinkSpill(string directory, TimeSpan maxAge, int limit, long bytes, Action? periodic = null,
        Func<long>? wallClock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _maxAgeMs = (long)maxAge.TotalMilliseconds;
        _limit = limit;
        _byteLimit = bytes;
        _wallClock = wallClock ?? (static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        System.IO.Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, LockName);
        try
        {
            _lock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        }
        catch (IOException exception)
        {
            throw new IOException($"the spill directory {directory} is held by another Battle process ({LockName}); " +
                "each Battle process needs its own (testing.battleProcessLink.spillPath)", exception);
        }
        _queue = new LinkWorkQueue<Action>("battle-spill", 4096, static action => action(), TimeSpan.FromSeconds(1), periodic);
        _queue.TryWrite(Open);
    }

    public string Directory => _directory;

    /// <summary>Results on disk not confirmed yet (every storage).</summary>
    public int Pending => Volatile.Read(ref _pending);

    public long PendingBytes => Interlocked.Read(ref _pendingBytes);

    /// <summary>At 10 000 results or 64 MiB (by default) the Battle process takes no new match.</summary>
    public bool Full => Pending >= _limit || PendingBytes >= _byteLimit;

    public long Written => Interlocked.Read(ref _written);
    public long Rejected => Interlocked.Read(ref _rejected);
    public long Replayed => Interlocked.Read(ref _replayed);

    internal LinkWorkQueue<Action> Queue => _queue;

    /// <summary>Queues the end of a confirmed result; <paramref name="after"/> runs on the spill thread once it is written.</summary>
    public bool TryDone(LinkOutboxEntry entry, Action? after = null) => _queue.TryWrite(() =>
    {
        try
        {
            DoneNow(entry.StorageIdentity, entry.Type, entry.Key);
        }
        finally
        {
            after?.Invoke();
        }
    });

    /// <summary>Waits until every operation queued before this call ran.</summary>
    public bool Flush(TimeSpan limit)
    {
        using var done = new ManualResetEventSlim();
        return _queue.TryWrite(done.Set) && done.Wait(limit);
    }

    public static string FileId(Guid? identity) => identity?.ToString("D") ?? "none";

    public string PathOf(Guid? identity) => Path.Combine(_directory, FileId(identity) + ".jsonl");

    /// <summary>On the spill thread: writes the result once (its replay payload), flushed to the disk.</summary>
    public void AppendNow(LinkOutboxEntry entry)
    {
        var id = FileId(entry.StorageIdentity);
        var keys = KeysOf(id);
        if (keys.ContainsKey((entry.Type, entry.Key)))
            return;
        var record = new LinkSpillRecord(Result, entry.StorageIdentity, entry.Type, entry.Key, entry.AtUnixMs,
            entry.ReplayPayload ?? entry.Payload, entry.Required);
        int size;
        try
        {
            size = WriteLine(StreamOf(id, entry.StorageIdentity), record);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Close(id);
            throw;
        }
        keys[(entry.Type, entry.Key)] = size;
        Interlocked.Increment(ref _pending);
        Interlocked.Add(ref _pendingBytes, size);
        Interlocked.Increment(ref _written);
    }

    /// <summary>On the spill thread: the result is confirmed; a file with nothing left is removed.</summary>
    public void DoneNow(Guid? identity, LinkType type, string key)
    {
        var id = FileId(identity);
        if (!_index.TryGetValue(id, out var keys) || !keys.Remove((type, key), out var size))
            return;
        Interlocked.Decrement(ref _pending);
        Interlocked.Add(ref _pendingBytes, -size);
        if (keys.Count == 0)
        {
            Close(id);
            TryDelete(PathOf(identity));
            _index.Remove(id);
            return;
        }
        try
        {
            WriteLine(StreamOf(id, identity), new LinkSpillRecord(DoneKind, identity, type, key, _wallClock(), null, LinkConfirm.None));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Close(id);
            ConsoleLog.Error($"Battle spill: the end of {LinkLines.Name(type)} {key} could not be written ({LinkLines.Describe(exception)}); " +
                "after a restart it is sent once more (the town ignores it by its key).");
        }
    }

    /// <summary>Whether the file of this storage holds a result <paramref name="inMemory"/> does not know.</summary>
    public bool HasPendingBeyond(Guid? identity, Func<LinkType, string, bool> inMemory) =>
        _index.TryGetValue(FileId(identity), out var keys) && keys.Keys.Any(key => !inMemory(key.Type, key.Key));

    /// <summary>On the spill thread.</summary>
    public int ReplayNow(Guid? identity, Func<LinkType, string, bool> inMemory, Func<LinkSpillRecord, bool> deliver)
    {
        var id = FileId(identity);
        if (!_index.TryGetValue(id, out var keys) || keys.Count == 0)
            return 0;
        var pending = ReadPending(PathOf(identity), identity, out _);
        if (pending is null)
            return 0;
        var now = _wallClock();
        var delivered = 0;
        var old = new List<LinkSpillRecord>();
        foreach (var record in pending.Values.OrderBy(item => item.AtUnixMs))
        {
            if (!keys.ContainsKey((record.Type, record.Key!)))
                continue;
            if (record.AtUnixMs < now - _maxAgeMs)
            {
                old.Add(record);
                continue;
            }
            if (inMemory(record.Type, record.Key!))
                continue;
            if (!deliver(record))
                break;
            delivered++;
        }
        if (old.Count > 0)
        {
            Reject(old, identity);
            foreach (var record in old)
                DoneNow(identity, record.Type, record.Key!);
        }
        Interlocked.Add(ref _replayed, delivered);
        return delivered;
    }

    /// <summary>The storages other than <paramref name="identity"/> with results on disk, and how many.</summary>
    public List<(string Storage, int Count)> Others(Guid? identity)
    {
        var id = FileId(identity);
        return _index.Where(item => item.Key != id && item.Value.Count > 0).Select(item => (item.Key, item.Value.Count)).ToList();
    }

    /// <summary>Runs what is queued (10 s at most), closes the files and gives the directory back.</summary>
    public void Dispose()
    {
        if (_queue.Stop(TimeSpan.FromSeconds(10)))
            foreach (var id in _open.Keys.ToArray())
                Close(id);
        try
        {
            _lock.Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Error($"Battle spill: {LockName} could not be closed ({LinkLines.Describe(exception)}).");
        }
    }

    /// <summary>At the start, on the spill thread: every file compacted, results past the age limit rejected.</summary>
    private void Open()
    {
        foreach (var path in System.IO.Directory.EnumerateFiles(_directory, "*.jsonl"))
        {
            var name = Path.GetFileName(path);
            if (name.Equals(RejectedName, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                Compact(path, Path.GetFileNameWithoutExtension(name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ConsoleLog.Error($"Battle spill: {name} could not be read ({LinkLines.Describe(exception)}); it stays as it is.");
            }
        }
        if (Pending > 0)
            ConsoleLog.Warning($"Battle spill: {Pending} result(s) the town has not confirmed are on disk in {_directory}; " +
                "they are sent to the town with the same storage after its Welcome.");
    }

    private void Compact(string path, string id)
    {
        Guid? identity = id == "none" ? null : Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty;
        if (identity == Guid.Empty)
        {
            ConsoleLog.Error($"Battle spill: {Path.GetFileName(path)} is not named after a storage identity; it is never sent.");
            return;
        }
        var pending = ReadPending(path, identity, out var malformed);
        if (pending is null)
            return;
        if (malformed > 0)
            ConsoleLog.Warning($"Battle spill: {malformed} unreadable line(s) in {Path.GetFileName(path)} (a write cut by a stop or a full disk) are left out.");
        var now = _wallClock();
        var old = pending.Values.Where(record => record.AtUnixMs < now - _maxAgeMs).ToList();
        if (old.Count > 0)
        {
            Reject(old, identity);
            foreach (var record in old)
                pending.Remove((record.Type, record.Key!));
        }
        if (pending.Count == 0)
        {
            TryDelete(path);
            return;
        }
        var temporary = path + ".compact";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            WriteLine(stream, new LinkSpillRecord(Header, identity, 0, null, now, null, LinkConfirm.None));
            foreach (var record in pending.Values.OrderBy(item => item.AtUnixMs))
                WriteLine(stream, record);
        }
        File.Move(temporary, path, overwrite: true);
        var keys = KeysOf(id);
        foreach (var record in pending.Values)
        {
            var size = (record.Payload?.Length ?? 0) + record.Key!.Length + 64;
            keys[(record.Type, record.Key)] = size;
            Interlocked.Increment(ref _pending);
            Interlocked.Add(ref _pendingBytes, size);
        }
    }

    private static Dictionary<(LinkType Type, string Key), LinkSpillRecord>? ReadPending(string path, Guid? identity, out int malformed)
    {
        malformed = 0;
        var pending = new Dictionary<(LinkType, string), LinkSpillRecord>();
        if (!File.Exists(path))
            return pending;
        var first = true;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;
            LinkSpillRecord? record;
            try
            {
                record = JsonSerializer.Deserialize(line, LinkJsonContext.Default.LinkSpillRecord);
            }
            catch (JsonException)
            {
                malformed++;
                continue;
            }
            if (record is null)
            {
                malformed++;
                continue;
            }
            if (first)
            {
                first = false;
                if (record.Kind != Header || record.StorageIdentity != identity)
                {
                    ConsoleLog.Error($"Battle spill: {Path.GetFileName(path)} does not start with the header of storage " +
                        $"{FileId(identity)}; its results are never sent.");
                    return null;
                }
                continue;
            }
            if (record.Key is null)
            {
                malformed++;
                continue;
            }
            if (record.Kind == Result && record.StorageIdentity == identity && record.Payload is not null)
                pending[(record.Type, record.Key)] = record;
            else if (record.Kind == DoneKind)
                pending.Remove((record.Type, record.Key));
            else
                malformed++;
        }
        return pending;
    }

    private void Reject(List<LinkSpillRecord> records, Guid? identity)
    {
        using (var stream = new FileStream(Path.Combine(_directory, RejectedName), FileMode.Append, FileAccess.Write, FileShare.Read))
            foreach (var record in records)
                WriteLine(stream, record);
        Interlocked.Add(ref _rejected, records.Count);
        ConsoleLog.Error($"Battle spill: {records.Count} result(s) of storage {FileId(identity)} are older than " +
            $"{TimeSpan.FromMilliseconds(_maxAgeMs).TotalDays:0} days and are never sent (the storage may no longer know " +
            $"whether it applied them); they are kept in {RejectedName}: {string.Join(", ", records.Take(8).Select(record => record.Key))}" +
            (records.Count > 8 ? ", …" : "") + ".");
    }

    private Dictionary<(LinkType, string), long> KeysOf(string id)
    {
        if (!_index.TryGetValue(id, out var keys))
            _index[id] = keys = [];
        return keys;
    }

    /// <summary>
    /// The open file of a storage; opened (without a buffer of the process) with its header when it is new, or after one newline when its
    /// last line was cut by a failed write.
    /// </summary>
    private FileStream StreamOf(string id, Guid? identity)
    {
        if (_open.TryGetValue(id, out var stream))
            return stream;
        var path = PathOf(identity);
        var fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
        var cut = !fresh && !EndsWithNewline(path);
        stream = OpenHook is { } open
            ? open(path)
            : new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
        try
        {
            if (fresh)
                WriteLine(stream, new LinkSpillRecord(Header, identity, 0, null, _wallClock(), null, LinkConfirm.None));
            else if (cut)
            {
                stream.Write("\n"u8);
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            DisposeQuietly(stream, id);
            throw;
        }
        _open[id] = stream;
        return stream;
    }

    private static bool EndsWithNewline(string path)
    {
        using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        if (probe.Length == 0)
            return true;
        probe.Seek(-1, SeekOrigin.End);
        return probe.ReadByte() == '\n';
    }

    private void Close(string id)
    {
        if (_open.Remove(id, out var stream))
            DisposeQuietly(stream, id);
    }

    /// <summary>A file that cannot be closed (the disk failed) is an ERROR, never an exception of the stop.</summary>
    private static void DisposeQuietly(FileStream stream, string id)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Error($"Battle spill: the file of storage {id} could not be closed ({LinkLines.Describe(exception)}).");
        }
    }

    /// <summary>One line, written whole in one call and flushed to the disk (fsync) before the call returns.</summary>
    private static int WriteLine(FileStream stream, LinkSpillRecord record)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(record, LinkJsonContext.Default.LinkSpillRecord);
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        stream.Write(line);
        stream.Flush(flushToDisk: true);
        return line.Length;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
