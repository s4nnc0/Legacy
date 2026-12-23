using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The battle-result journal of <c>testing.persistence: journal</c>.</summary>
internal sealed class ResultJournal : IDisposable
{
    /// <summary>The most results the journal holds that are not done.</summary>
    public const int DefaultLimit = 10_000;

    /// <summary>The most results one group of the writer holds.</summary>
    public const int GroupLimit = 64;

    /// <summary>The oldest a result not done may be at a start; an older one is for an operator to decide.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(7);

    /// <summary>How long the storage keeps the key of an applied result: longer than any result waits here.</summary>
    public static readonly TimeSpan AppliedRetention = TimeSpan.FromDays(30);

    /// <summary>The pauses of the writer's replay after a transient error (the last one repeats).</summary>
    public static readonly TimeSpan[] ReplayBackoff =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10),
    ];

    /// <summary>The file beside the journal that keeps the results a storage refused for good.</summary>
    public const string RejectedFileName = "persistence-rejected.jsonl";

    private const string Kind = "legacy-battle-results";

    private static readonly Lock s_rejected = new();

    private readonly Lock _gate = new();
    private readonly FileStream _file;
    private readonly LinkedList<PendingResult> _undone = new();
    private readonly Dictionary<Guid, LinkedListNode<PendingResult>> _byId = [];
    private readonly byte[] _header;
    private long _group;
    private string? _broken;
    private bool _closed;
    private long _appended;
    private long _confirmed;

    private ResultJournal(FileStream file, string path, string directory, Guid identity, string storage, int limit, long group)
    {
        _file = file;
        Path = path;
        Directory = directory;
        Identity = identity;
        Storage = storage;
        Limit = limit;
        _group = group;
        _header = Header(identity, storage);
    }

    public string Path { get; }

    public string Directory { get; }

    public Guid Identity { get; }

    public string Storage { get; }

    public int Limit { get; }

    public int Depth
    {
        get
        {
            lock (_gate)
                return _undone.Count;
        }
    }

    /// <summary>The oldest result not done (the next one to apply), or null.</summary>
    public PendingResult? Oldest
    {
        get
        {
            lock (_gate)
                return _undone.First?.Value;
        }
    }

    public PendingResult[] NotDone
    {
        get
        {
            lock (_gate)
                return [.. _undone];
        }
    }

    public bool Holds(Guid resultId)
    {
        lock (_gate)
            return _byId.ContainsKey(resultId);
    }

    /// <summary>Why the journal takes nothing more (a write it could not cut back), or null.</summary>
    public string? Broken => Volatile.Read(ref _broken);

    public long Appended => Interlocked.Read(ref _appended);

    public long Confirmed => Interlocked.Read(ref _confirmed);

    /// <summary>The file's length now.</summary>
    public long Length
    {
        get
        {
            lock (_gate)
                return _file.Length;
        }
    }

    /// <summary>The length of the file's header (the file's whole length once every result is done and it is cut back).</summary>
    public int HeaderLength => _header.Length;

    /// <summary>Hook: true for a write that stops after half its bytes with an <see cref="IOException"/>.</summary>
    internal Func<bool>? FailWrite { get; set; }

    /// <summary>
    /// The journal's directory for <c>testing.persistenceJournal</c>: the configured one, or by default
    /// <c>%LOCALAPPDATA%\Legacy\results</c>.
    /// </summary>
    public static string DirectoryFor(string configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultDirectory() : System.IO.Path.GetFullPath(configured);

    public static string DefaultDirectory()
    {
        if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } state)
            return System.IO.Path.GetFullPath(state.Split(':')[0]);
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Legacy", "results");
    }

    /// <summary>Whether <paramref name="directory"/> lies under OneDrive (its sync and locks break the fsync's promise).</summary>
    public static bool UnderOneDrive(string directory)
    {
        var full = System.IO.Path.GetFullPath(directory);
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } root &&
                full.StartsWith(System.IO.Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                return true;
        return full.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            .Any(part => part.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase));
    }

    public static string PathOf(string directory, Guid identity) =>
        System.IO.Path.Combine(directory, identity.ToString("D") + ".jsonl");

    /// <summary>What <see cref="Open"/> found.</summary>
    internal sealed record Opening(ResultJournal? Journal, string? Problem, string Path, long Cut, int Done, int Undone);

    public static Opening Open(string directory, Guid identity, string storage, bool required, int limit, DateTimeOffset now)
    {
        var path = PathOf(directory, identity);
        if (!required && !File.Exists(path))
            return new Opening(null, null, path, 0, 0, 0);
        FileStream file;
        try
        {
            if (required)
                System.IO.Directory.CreateDirectory(directory);
            file = new FileStream(path, required ? FileMode.OpenOrCreate : FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            var problem = $"the journal {path} cannot be opened for writing without sharing ({exception.GetType().Name}: " +
                $"{FirstLine(exception)}); another server over the same storage holds it, or the directory is not writable";
            return required ? throw Refusal(problem) : new Opening(null, problem, path, 0, 0, 0);
        }
        try
        {
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            var scan = Scan(bytes, identity, now);
            if (scan.Problem is { } problem)
            {
                file.Dispose();
                var text = $"the journal {path} is not applied: {problem}";
                return required ? throw Refusal(text) : new Opening(null, text, path, 0, 0, 0);
            }
            var journal = new ResultJournal(file, path, directory, identity, storage, limit, scan.Group);
            if (scan.NeedsHeader || scan.GoodEnd < bytes.Length)
                journal.CutTo(scan.GoodEnd, scan.NeedsHeader);
            foreach (var (result, _) in scan.Undone)
            {
                var pending = new PendingResult(result, ReplayRoll, static _ => { });
                pending.Release(BattleResults.Journaled);
                journal._byId[result.ResultId] = journal._undone.AddLast(pending);
            }
            return new Opening(journal, null, path, bytes.Length - scan.GoodEnd, scan.Done, scan.Undone.Count);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public static int CountNotDone(string directory, Guid identity, DateTimeOffset now, out string path)
    {
        path = PathOf(directory, identity);
        if (!File.Exists(path))
            return 0;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException($"The journal {path} cannot be read ({FirstLine(exception)}); a server holds it.", exception);
        }
        var scan = Scan(bytes, identity, now, checkAge: false);
        if (scan.Problem is { } problem)
            throw new InvalidOperationException($"The journal {path} cannot be read: {problem}.");
        return scan.Undone.Count;
    }

    /// <summary>Writes <paramref name="group"/> as one group with one fsync; true once every result of it is held here.</summary>
    public bool TryAppend(IReadOnlyList<PendingResult> group, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(group);
        refusal = null;
        if (group.Count == 0)
            return true;
        var at = DateTimeOffset.UtcNow;
        var lines = group.Select(pending => (pending, Line: RecordLine(pending.Result, at))).ToArray();
        lock (_gate)
        {
            var fresh = lines.Where(item => !_byId.ContainsKey(item.pending.Result.ResultId)).ToArray();
            if (fresh.Length == 0)
                return true;
            if (_closed || _broken is not null)
            {
                refusal = _closed ? "the journal is closed" : _broken;
                return false;
            }
            if (_undone.Count + fresh.Length > Limit)
            {
                refusal = $"the journal holds {_undone.Count} results not applied yet, and its limit is {Limit}";
                return false;
            }
            var number = _group + 1;
            var crc = 0u;
            var size = 0;
            foreach (var (_, line) in fresh)
            {
                crc = Crc32.Append(crc, line);
                size += line.Length;
            }
            var groupLine = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"{{\"group\":{number},\"count\":{fresh.Length},\"crc\":{crc}}}\n"));
            var bytes = new byte[size + groupLine.Length];
            var offset = 0;
            foreach (var (_, line) in fresh)
            {
                line.CopyTo(bytes, offset);
                offset += line.Length;
            }
            groupLine.CopyTo(bytes, offset);
            try
            {
                Write(bytes, sync: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                refusal = $"the journal could not be written ({exception.GetType().Name}: {FirstLine(exception)})";
                return false;
            }
            _group = number;
            foreach (var (pending, _) in fresh)
                _byId[pending.Result.ResultId] = _undone.AddLast(pending);
        }
        Interlocked.Add(ref _appended, lines.Length);
        return true;
    }

    /// <summary>The storage holds <paramref name="pending"/> (or refused it for good): one done line, no fsync.</summary>
    public void Done(PendingResult pending)
    {
        var line = Encoding.ASCII.GetBytes($"{{\"done\":\"{pending.Result.ResultId:D}\"}}\n");
        lock (_gate)
        {
            if (!_byId.Remove(pending.Result.ResultId, out var node))
                return;
            _undone.Remove(node);
            Interlocked.Increment(ref _confirmed);
            if (_closed || _broken is not null)
                return;
            try
            {
                Write(line, sync: false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Cut back already; without its line the result is only applied again later, as a no-op.
            }
        }
    }

    /// <summary>
    /// With every result done, cuts the file back to its header with one fsync (true); false while a result is not done or the journal is
    /// broken or closed.
    /// </summary>
    public bool Compact()
    {
        lock (_gate)
        {
            if (_undone.Count != 0 || _closed || _broken is not null)
                return false;
            if (_file.Length == _header.Length && _group == 0)
                return true;
            try
            {
                _file.SetLength(0);
                _file.Position = 0;
                _file.Write(_header);
                _file.Flush(flushToDisk: true);
                _group = 0;
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An empty or cut header is read as a new journal at the next start; this process writes no more.
                _broken = $"the journal could not be cut back to its header ({exception.GetType().Name}: {FirstLine(exception)})";
                return false;
            }
        }
    }

    public string WriteRejected(BattleResult result, string error)
    {
        var path = System.IO.Path.Combine(Directory, RejectedFileName);
        var line = Encoding.UTF8.GetBytes("{\"identity\":\"" + Identity.ToString("D") + "\",\"at\":" +
            JsonSerializer.Serialize(DateTimeOffset.UtcNow) + ",\"error\":" + JsonSerializer.Serialize(error) + ",\"result\":" +
            JsonSerializer.Serialize(result) + "}\n");
        lock (s_rejected)
        {
            using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 1);
            file.Write(line);
            file.Flush(flushToDisk: true);
        }
        return $"{path} (one line, fsync)";
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            _file.Dispose();
        }
    }

    /// <summary>The draw of a lost star for a result read back from the file (the battle's own draw is gone with its process).</summary>
    internal static int ReplayRoll(int bound) => Random.Shared.Next(bound);

    /// <summary>Under the lock: appends <paramref name="bytes"/>; on any error cuts the file back to where the write began.</summary>
    private void Write(byte[] bytes, bool sync)
    {
        var before = _file.Length;
        try
        {
            _file.Position = before;
            if (FailWrite?.Invoke() == true)
            {
                _file.Write(bytes, 0, bytes.Length / 2);
                throw new IOException("The disk failed in the middle of a journal write.");
            }
            _file.Write(bytes);
            if (sync)
                _file.Flush(flushToDisk: true);
        }
        catch
        {
            try
            {
                _file.SetLength(before);
                _file.Position = before;
                _file.Flush(flushToDisk: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                _broken = $"a failed write could not be cut back ({exception.GetType().Name}: {FirstLine(exception)})";
            }
            throw;
        }
    }

    /// <summary>
    /// At the start, before anything is appended: the file cut to <paramref name="end"/>, with a header when it has none.
    /// </summary>
    private void CutTo(long end, bool header)
    {
        lock (_gate)
        {
            _file.SetLength(header ? 0 : end);
            _file.Position = _file.Length;
            if (header)
            {
                _file.Write(_header);
                _group = 0;
            }
            _file.Flush(flushToDisk: true);
        }
    }

    private static InvalidDataException Refusal(string text) =>
        new($"testing.persistence journal: {text}; the server does not start.");

    private static string FirstLine(Exception exception) => exception.Message.Split('\n')[0].Trim();

    private static byte[] Header(Guid identity, string storage) => Encoding.ASCII.GetBytes(
        $"{{\"journal\":\"{Kind}\",\"version\":1,\"identity\":\"{identity:D}\",\"storage\":{JsonSerializer.Serialize(storage)}}}\n");

    /// <summary>One result's line; the default serializer writes ASCII only.</summary>
    internal static byte[] RecordLine(BattleResult result, DateTimeOffset at)
    {
        var payload = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"\"id\":\"{result.ResultId:D}\",\"kind\":{(int)result.Kind},\"at\":\"{at.ToUniversalTime():O}\",\"result\":") +
            JsonSerializer.Serialize(result) + "}");
        var prefix = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"crc\":{Crc32.Append(0, payload)},"));
        var line = new byte[prefix.Length + payload.Length + 1];
        prefix.CopyTo(line, 0);
        payload.CopyTo(line, prefix.Length);
        line[^1] = (byte)'\n';
        return line;
    }

    /// <summary>What a journal file holds.</summary>
    internal sealed record JournalScan(string? Problem, long GoodEnd, bool NeedsHeader, long Group,
        List<(BattleResult Result, DateTimeOffset At)> Undone, int Done);

    /// <summary>Reads a journal file.</summary>
    internal static JournalScan Scan(byte[] bytes, Guid identity, DateTimeOffset now, bool checkAge = true)
    {
        JournalScan Problem(string text) => new(text, 0, false, 0, [], 0);
        var firstEnd = Array.IndexOf(bytes, (byte)'\n');
        // Empty, or a header cut before its end: nothing after a header was ever written.
        if (firstEnd < 0)
            return new JournalScan(null, 0, true, 0, [], 0);
        if (!TryHeader(bytes.AsSpan(0, firstEnd), out var named))
            return Problem("its first line is not a journal header");
        if (named != identity)
            return Problem($"its header names the storage identity {named:D}, and this storage is {identity:D} (another storage's journal)");
        var records = new List<(Guid Id, BattleResult Result, DateTimeOffset At)>();
        var done = new HashSet<Guid>();
        var pending = new List<(Guid Id, BattleResult Result, DateTimeOffset At)>();
        var pendingCrc = 0u;
        long goodEnd = firstEnd + 1;
        long group = 0;
        long? damage = null;
        var position = firstEnd + 1;
        while (position < bytes.Length)
        {
            var end = Array.IndexOf(bytes, (byte)'\n', position);
            if (end < 0)
                break;
            var line = bytes.AsSpan(position, end - position);
            var whole = bytes.AsSpan(position, end - position + 1);
            var start = position;
            position = end + 1;
            switch (Classify(line, out var record, out var groupLine, out var doneId, out var unreadable))
            {
                case LineKind.Record:
                    pending.Add(record);
                    pendingCrc = Crc32.Append(pendingCrc, whole);
                    continue;
                case LineKind.Unreadable:
                    return Problem($"the result at byte {start} has a whole line that cannot be read back ({unreadable})");
                case LineKind.Group:
                    var complete = pending.Count > 0 && groupLine.Count == pending.Count && groupLine.Crc == pendingCrc;
                    if (damage is null && complete && groupLine.Number == group + 1)
                    {
                        records.AddRange(pending);
                        group = groupLine.Number;
                        goodEnd = position;
                    }
                    else if (damage is not null && complete)
                        return Problem($"a damaged group at byte {damage} lies before the whole group {groupLine.Number} at byte {start} " +
                            "(a damaged disk)");
                    else
                        damage ??= start;
                    break;
                case LineKind.Done:
                    if (damage is null && pending.Count == 0)
                    {
                        done.Add(doneId);
                        goodEnd = position;
                    }
                    else
                        damage ??= start;
                    break;
                default:
                    damage ??= start;
                    break;
            }
            pending.Clear();
            pendingCrc = 0;
        }
        var undone = new List<(BattleResult Result, DateTimeOffset At)>();
        var seen = new HashSet<Guid>();
        foreach (var (id, result, at) in records)
        {
            if (done.Contains(id) || !seen.Add(id))
                continue;
            if (checkAge && at < now - MaximumAge)
                return Problem($"the result {id:D} not applied yet was journaled at {at:O}, more than {MaximumAge.TotalDays:0} days " +
                    $"ago; whether its key is still kept ({AppliedRetention.TotalDays:0} days) is not known, so an operator decides");
            undone.Add((result, at));
        }
        return new JournalScan(null, goodEnd, false, group, undone, done.Count);
    }

    private enum LineKind { Other, Record, Unreadable, Group, Done }

    private static LineKind Classify(ReadOnlySpan<byte> line, out (Guid Id, BattleResult Result, DateTimeOffset At) record,
        out (long Number, int Count, uint Crc) group, out Guid done, out string unreadable)
    {
        record = default;
        group = default;
        done = default;
        unreadable = "";
        ReadOnlySpan<byte> crcPrefix = "{\"crc\":"u8;
        if (line.StartsWith(crcPrefix))
        {
            var comma = line.IndexOf((byte)',');
            if (comma < 0 || !uint.TryParse(line[crcPrefix.Length..comma], NumberStyles.None, CultureInfo.InvariantCulture, out var crc) ||
                Crc32.Append(0, line[(comma + 1)..]) != crc)
                return LineKind.Other;
            try
            {
                using var document = JsonDocument.Parse(line.ToArray());
                var root = document.RootElement;
                var id = root.GetProperty("id").GetGuid();
                var at = root.GetProperty("at").GetDateTimeOffset();
                var result = root.GetProperty("result").Deserialize<BattleResult>() ?? throw new JsonException("no result");
                if (result.ResultId != id || (int)result.Kind != root.GetProperty("kind").GetInt32())
                    throw new JsonException("its id or kind differs from its result's");
                record = (id, result, at);
                return LineKind.Record;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or
                                                  KeyNotFoundException or NotSupportedException or ArgumentException)
            {
                unreadable = $"{exception.GetType().Name}: {FirstLine(exception)}";
                return LineKind.Unreadable;
            }
        }
        try
        {
            using var document = JsonDocument.Parse(line.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return LineKind.Other;
            if (root.TryGetProperty("group", out var number) && root.TryGetProperty("count", out var count) &&
                root.TryGetProperty("crc", out var sum))
            {
                group = (number.GetInt64(), count.GetInt32(), sum.GetUInt32());
                return LineKind.Group;
            }
            if (root.TryGetProperty("done", out var id) && root.EnumerateObject().Count() == 1)
            {
                done = id.GetGuid();
                return LineKind.Done;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
        }
        return LineKind.Other;
    }

    private static bool TryHeader(ReadOnlySpan<byte> line, out Guid identity)
    {
        identity = Guid.Empty;
        try
        {
            using var document = JsonDocument.Parse(line.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("journal", out var kind) || kind.GetString() != Kind ||
                !root.TryGetProperty("version", out var version) || version.GetInt32() != 1 ||
                !root.TryGetProperty("identity", out var named))
                return false;
            identity = named.GetGuid();
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>CRC-32 (IEEE 802.3, reflected, as zlib computes it).</summary>
internal static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(index =>
    {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++)
            value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
        return value;
    }).ToArray();

    public static uint Append(uint crc, ReadOnlySpan<byte> bytes)
    {
        var value = ~crc;
        foreach (var item in bytes)
            value = Table[(value ^ item) & 0xFF] ^ (value >> 8);
        return ~value;
    }
}
