using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The wire guard of one Battle connection (<see cref="NpcViewsTestingRule"/>): a mirror of the client's 128 role records kept from the
/// very bytes the connection is sent, in the order it is sent them.
/// </summary>
public sealed class SeatWire
{
    /// <summary>A line with the counters at most this often per connection, and one at its end.</summary>
    public static readonly TimeSpan LineInterval = TimeSpan.FromSeconds(30);

    public const string LinePrefix = "wire Battle[";

    private const int Roles = 128;
    private const int ParseBuckets = 24;

    public static NpcViewsTestingRule Rule { get; private set; } = NpcViewsTestingRule.Shared;

    /// <summary>The guards of the open Battle connections (by connection id).</summary>
    internal static readonly ConcurrentDictionary<long, SeatWire> Live = new();

    /// <summary>The rule of every Battle connection opened afterwards.</summary>
    public static void Use(NpcViewsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.npcViews has an unknown value ({(int)rule}).");
        if (!Built(rule))
            throw new InvalidDataException(NotBuiltLine(rule));
        Rule = rule;
        NpcIds.Use(rule);
    }

    /// <summary>The values this server runs: shared, watch, permuted, shifted, wide and auto.</summary>
    public static bool Built(NpcViewsTestingRule rule) =>
        rule is NpcViewsTestingRule.Shared or NpcViewsTestingRule.Watch or NpcViewsTestingRule.Permuted or NpcViewsTestingRule.Shifted
            or NpcViewsTestingRule.Wide or NpcViewsTestingRule.Auto;

    public static string Name(NpcViewsTestingRule rule) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(rule.ToString());

    public static string NotBuiltLine(NpcViewsTestingRule rule) =>
        $"testing.npcViews {Name(rule)} is not built in this server (it runs shared, watch, permuted, shifted, wide or auto); the server does not start with it.";

    public static string StartLine(NpcViewsTestingRule rule) => rule is NpcViewsTestingRule.Wide or NpcViewsTestingRule.Auto
        ? WideStartLine(rule)
        : rule is NpcViewsTestingRule.Permuted or NpcViewsTestingRule.Shifted
        ? $"NPC views: {Name(rule)} (every seat holds every group, each under its own numbering of the NPC roles 8..119: the " +
          "shared id x is the role 8 + (45 (x - 8) + 4 seat + 1) mod 112 on that seat, the lieutenants' 120..127 the same on every " +
          "seat; every C2S role field is read back through the reporter's numbering, and an event naming an NPC role its client " +
          "does not hold (no S2C 29 named it, or its S2C 33 is 2 s old or more) is not applied" +
          (rule == NpcViewsTestingRule.Shifted
              ? "; the world names the NPCs 128..961 (the shared id x as 128 + 7 (x - 8)) and its arrays hold 1024 ids" : "") +
          "; each Battle connection's wire guard mirrors the client's 128 role records and takes out every crash-class event " +
          $"for an unbuilt record: one \"{LinePrefix}...\" line per connection every {LineInterval.TotalSeconds:0} s and at its end)."
        : rule == NpcViewsTestingRule.Watch
        ? "NPC views: watch (every client is sent the same NPC roles, byte for byte; each Battle connection's wire guard mirrors " +
          "the client's 128 role records from the bytes it is sent and counts the crash-class events for an unbuilt record, " +
          "S2C 29 over a record in use (inUse), events for a freed record (stale), S2C 29 and 32 that build nothing (void29, void32), " +
          "S2C 29 of a layout entry the server cannot read (unjudged29) and unknown " +
          $"ids: one \"{LinePrefix}...\" line per connection every {LineInterval.TotalSeconds:0} s and at its end)."
        : $"NPC views: {Name(rule)} (every client is sent the same NPC roles 8..127; no wire guard).";

    /// <summary>
    /// The start line of wide and auto: each client names an NPC only by the role its own S2C 29 gave it in its own 128 records, so each
    /// seat holds only the groups of its own view.
    /// </summary>
    private static string WideStartLine(NpcViewsTestingRule rule) =>
        $"NPC views: {Name(rule)} (" +
        (rule == NpcViewsTestingRule.Auto ? "a Confront (battle mode 0 or 1) of two players or more when it is built runs wide, every other match shared; " : "") +
        "under wide each seat holds only the groups near its player, each under the seat's own NPC roles 8..119 (the lieutenants' " +
        "120..127 the same on every seat): a group enters a client's view whole with its S2C 29 and leaves it with its S2C 33 only " +
        "for that seat's own wants, the farthest first, an owner's group only after its handover; the world names the NPCs 128..1023 " +
        "first and holds 1024 ids; every C2S role field is read back through the reporter's view, and an event naming an NPC role its " +
        "client does not hold is not applied; each Battle connection's wire guard mirrors the client's 128 role records and takes out " +
        $"every crash-class event for an unbuilt record: one \"{LinePrefix}...\" line per connection every {LineInterval.TotalSeconds:0} s and at its end).";

    /// <summary>The guard of a new Battle connection under the rule, or null under shared (the writes go on).</summary>
    public static SeatWire? Open(long connectionId)
    {
        if (Rule == NpcViewsTestingRule.Shared)
            return null;
        var wire = new SeatWire(connectionId, Rule, null);
        Live[connectionId] = wire;
        return wire;
    }

    private readonly long _connection;
    private readonly NpcViewsTestingRule _mode;
    private readonly bool _cut;
    private readonly byte[] _state = new byte[Roles];
    private readonly bool[] _built = new bool[Roles];
    private readonly bool[] _owned = new bool[Roles];
    private readonly List<(int Id, int Start)> _events = new(64);
    private readonly long[] _parse = new long[ParseBuckets];
    private FrozenSet<ushort>? _objects;
    private bool _objectsUnknown;
    private int _map = -1, _variant = -1, _battleMode = -1, _entry = -1;
    private long _packets, _world, _bootstraps, _unbuiltEvents, _inUseEvents, _stale, _unknown, _void29, _faults, _cutEvents;
    private long _void32, _unjudged29;
    private int _firstUnknown = -1;
    private long _nextLine, _linedWorld;
    private int _closed;

    internal SeatWire(long connectionId, NpcViewsTestingRule mode, FrozenSet<ushort>? objects)
    {
        _connection = connectionId;
        _mode = mode;
        _cut = mode is NpcViewsTestingRule.Permuted or NpcViewsTestingRule.Shifted or NpcViewsTestingRule.Wide or NpcViewsTestingRule.Auto;
        _objects = objects;
        _nextLine = Environment.TickCount64 + (long)LineInterval.TotalMilliseconds;
    }

    internal Action? FaultHook { get; set; }

    internal long UnbuiltEvents => Interlocked.Read(ref _unbuiltEvents);
    internal long InUseEvents => Interlocked.Read(ref _inUseEvents);
    internal long Stale => Interlocked.Read(ref _stale);
    internal long Unknown => Interlocked.Read(ref _unknown);
    internal long Void29 => Interlocked.Read(ref _void29);
    internal long Void32 => Interlocked.Read(ref _void32);
    internal long Unjudged29 => Interlocked.Read(ref _unjudged29);
    internal int Entry => _entry;
    internal long Faults => Interlocked.Read(ref _faults);
    internal long CutEvents => Interlocked.Read(ref _cutEvents);
    internal long WorldPackets => Interlocked.Read(ref _world);
    internal long Packets => Interlocked.Read(ref _packets);
    internal long Bootstraps => Interlocked.Read(ref _bootstraps);
    internal NpcViewsTestingRule Mode => _mode;

    /// <summary>One packet as it goes out: the same array unless the cut took events out of it.</summary>
    public byte[] Pass(byte[] packet)
    {
        try
        {
            FaultHook?.Invoke();
            Interlocked.Increment(ref _packets);
            if (packet is not { Length: >= 2 } || packet.Length > Transport.BattleTransportFrames.MaximumResponseLength)
                return packet;
            if (packet[0] == 0x02 && packet[1] == 0x06)
            {
                Bootstrap(packet);
                return packet;
            }
            if (packet[0] != 0x65 || packet.Length < 8)
                return packet;
            var started = Stopwatch.GetTimestamp();
            var result = World(packet);
            NoteParse(Stopwatch.GetElapsedTime(started));
            return result;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            if (Interlocked.Increment(ref _faults) == 1)
                ConsoleLog.Warning($"{LinePrefix}{_connection}] guard fault, the packet goes out unchanged: {exception.GetType().Name}: {exception.Message}");
            return packet;
        }
        finally
        {
            MaybeLine();
        }
    }

    /// <summary>A batch as it goes out, in order: the same list unless the cut changed a packet.</summary>
    public IReadOnlyList<byte[]> Pass(IReadOnlyList<byte[]> packets)
    {
        List<byte[]>? changed = null;
        for (var index = 0; index < packets.Count; index++)
        {
            var passed = Pass(packets[index]);
            if (!ReferenceEquals(passed, packets[index]))
                (changed ??= [.. packets])[index] = passed;
        }
        return changed ?? packets;
    }

    /// <summary>The connection ended: the last line, and the guard leaves the open set.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        Live.TryRemove(new KeyValuePair<long, SeatWire>(_connection, this));
        if (Interlocked.Read(ref _world) > 0 || Interlocked.Read(ref _faults) > 0)
            ConsoleLog.Info(Line(end: true));
    }

    /// <summary>The counters of this connection.</summary>
    public string Line(bool end = false)
    {
        var objects = _objects is { } set ? $"{set.Count} valid objects" : _objectsUnknown ? "objects unknown" : "no bootstrap";
        var (p50, p99) = Percentiles();
        return $"{LinePrefix}{_connection}] {Name(_mode)}{(end ? " end" : "")}: mode {_battleMode} map {_map} variant {_variant} entry {_entry} " +
            $"({objects}), {WorldPackets} world packets, unbuilt {UnbuiltEvents}{(_cut ? $" (cut {CutEvents})" : "")}, inUse {InUseEvents}, stale {Stale}, unknown {Unknown}" +
            $"{(_firstUnknown >= 0 ? $" (first id {_firstUnknown})" : "")}, void29 {Void29}, void32 {Void32}, unjudged29 {Unjudged29}, " +
            $"faults {Faults}, parse us p50 {p50:0.0} p99 {p99:0.0}.";
    }

    private void MaybeLine()
    {
        var now = Environment.TickCount64;
        if (now < Volatile.Read(ref _nextLine))
            return;
        Volatile.Write(ref _nextLine, now + (long)LineInterval.TotalMilliseconds);
        var world = Interlocked.Read(ref _world);
        if (world == _linedWorld)
            return;
        _linedWorld = world;
        ConsoleLog.Info(Line());
    }

    /// <summary>02:06: the record count at 32, the records (u16 length each) from 33, then the configuration (u16 length).</summary>
    private void Bootstrap(byte[] packet)
    {
        if (packet.Length < 35)
            return;
        var offset = 33;
        for (var record = 0; record < packet[32]; record++)
        {
            if (offset + 2 > packet.Length)
                return;
            offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset));
        }
        if (offset + 2 > packet.Length)
            return;
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset));
        var configuration = offset + 2;
        if (length < 34 || configuration + length > packet.Length)
            return;
        // Configuration: wire 16 the mode, 17 the map, 24..25 the task big-endian, 26 the layout variant, 32 the Campaign type, 33 the
        // melee type.
        _battleMode = packet[configuration + 16];
        _map = packet[configuration + 17];
        _variant = packet[configuration + 26];
        _entry = S2CLayout.EntryOf((byte)_battleMode, (byte)_map, (byte)_variant,
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(configuration + 24)), packet[configuration + 33], packet[configuration + 32]);
        Array.Clear(_state);
        Array.Clear(_built);
        Array.Clear(_owned);
        _objects = S2CLayout.ValidObjects(_entry);
        _objectsUnknown = _objects is null;
        Interlocked.Increment(ref _bootstraps);
        if (_objectsUnknown)
            ConsoleLog.Info($"{LinePrefix}{_connection}] {Name(_mode)}: mode {_battleMode} map {_map} variant {_variant} names no layout " +
                $"entry this server reads (entry {_entry}); " + (_cut
                    ? "every S2C 29 is not judged (unjudged29): one with no role is cut, its roles stay unbuilt, the crash class for them is cut."
                    : "every S2C 29 counts as building its roles (unjudged29), unbuilt counts the records no event built."));
    }

    private byte[] World(byte[] packet)
    {
        var payload = packet.AsSpan(7);
        _events.Clear();
        var complete = S2CLayout.TryRead(payload, _events, out var end);
        Interlocked.Increment(ref _world);
        List<(int Start, int End)>? cuts = null;
        foreach (var (id, start) in _events)
        {
            var body = start + S2CLayout.IdBits;
            var kind = S2CLayout.KindOf(id);
            if (kind == S2CLayout.Kind.Group)
            {
                if (Group(payload, body) || !_cut)
                    continue;
                (cuts ??= []).Add((start, start + S2CLayout.LengthOf(id)));
                continue;
            }
            // An event of the crash class for an unbuilt record changes nothing the mirror keeps (the client would fail on it).
            if (Crashes(kind, payload, body))
            {
                if (_cut)
                    (cuts ??= []).Add((start, start + S2CLayout.LengthOf(id)));
                continue;
            }
            Apply(kind, payload, body);
        }
        if (!complete)
        {
            Interlocked.Increment(ref _unknown);
            if (_firstUnknown < 0 && payload.Length * 8 - end >= S2CLayout.IdBits)
                _firstUnknown = (int)S2CLayout.Bits(payload, end, S2CLayout.IdBits);
        }
        if (!_cut || (cuts is null && complete))
            return packet;
        Interlocked.Add(ref _cutEvents, cuts?.Count ?? 0);
        return Rebuild(packet, end, cuts);
    }

    /// <summary>S2C 29: false when the cut takes it out, true otherwise.</summary>
    private bool Group(ReadOnlySpan<byte> payload, int body)
    {
        // The object is read with the maximum 0x2FF: a value above it becomes the maximum, so a wire object of 0x300..0x3FF is object 0x2FF
        // on the client.
        var objectId = (ushort)Math.Min(S2CLayout.Bits(payload, body, S2CLayout.GroupObjectBits), (uint)S2CLayout.LastObject);
        var first = (int)S2CLayout.Bits(payload, body + S2CLayout.GroupRolesOffset, S2CLayout.GroupRoleBits);
        if (_objectsUnknown)
        {
            Interlocked.Increment(ref _unjudged29);
            if (first >= S2CLayout.NoRole)
                return false;
            if (_cut)
                return true;
        }
        else
        {
            var valid = _objects is { } set && set.Contains(objectId);
            if (!valid || first >= S2CLayout.NoRole)
            {
                Interlocked.Increment(ref _void29);
                return first < S2CLayout.NoRole || (_objects is not null && !valid);
            }
        }
        for (var slot = 0; slot < S2CLayout.GroupRoleSlots; slot++)
        {
            var role = (int)S2CLayout.Bits(payload, body + S2CLayout.GroupRolesOffset + slot * S2CLayout.GroupRoleBits, S2CLayout.GroupRoleBits);
            if (role >= S2CLayout.NoRole)
                break;
            if (_state[role] == 1)
                Interlocked.Increment(ref _inUseEvents);
            _built[role] = true;
            _state[role] = 1;
            _owned[role] = true;
        }
        return true;
    }

    private bool Crashes(S2CLayout.Kind kind, ReadOnlySpan<byte> payload, int body)
    {
        int role;
        switch (kind)
        {
            case S2CLayout.Kind.Crash or S2CLayout.Kind.Authorize:
                role = (int)S2CLayout.Bits(payload, body, 7);
                break;
            case S2CLayout.Kind.Handover:
                role = (int)S2CLayout.Bits(payload, body + 5, 7);
                break;
            case S2CLayout.Kind.Flagged:
                if (S2CLayout.Bits(payload, body + S2CLayout.FlaggedBit, 1) == 0)
                    return false;
                role = (int)S2CLayout.Bits(payload, body, 7);
                break;
            case S2CLayout.Kind.Item:
                role = (int)S2CLayout.Bits(payload, body + S2CLayout.ItemRoleOffset, 8);
                if (role >= S2CLayout.NoRole)
                    return false;
                break;
            case S2CLayout.Kind.RecordZero:
                role = 0;
                break;
            default:
                return false;
        }
        if (!_built[role])
        {
            Interlocked.Increment(ref _unbuiltEvents);
            return true;
        }
        if (_state[role] == 0)
            Interlocked.Increment(ref _stale);
        return false;
    }

    private void Apply(S2CLayout.Kind kind, ReadOnlySpan<byte> payload, int body)
    {
        switch (kind)
        {
            case S2CLayout.Kind.Handover:
                _owned[S2CLayout.Bits(payload, body + 5, 7)] = false;
                break;
            case S2CLayout.Kind.Authorize:
                _owned[S2CLayout.Bits(payload, body, 7)] = true;
                break;
            case S2CLayout.Kind.Defeat:
            {
                var role = S2CLayout.Bits(payload, body, 7);
                if (_state[role] != 0)
                    _state[role] = 2;
                break;
            }
            case S2CLayout.Kind.Release:
            {
                var role = S2CLayout.Bits(payload, body, 7);
                if (_state[role] != 0)
                {
                    _state[role] = 0;
                    _owned[role] = false;
                }
                break;
            }
            case S2CLayout.Kind.Spawn:
            {
                if (S2CLayout.Bits(payload, body + S2CLayout.SpawnLifeOffset, S2CLayout.SpawnLifeBits) == 0)
                {
                    Interlocked.Increment(ref _void32);
                    break;
                }
                var role = S2CLayout.Bits(payload, body + S2CLayout.SpawnRoleOffset, 7);
                _built[role] = true;
                _state[role] = 1;
                _owned[role] = false;
                break;
            }
        }
    }

    /// <summary>The packet with its header and only the bits that are kept, then event 0 and zero padding.</summary>
    private static byte[] Rebuild(byte[] packet, int end, List<(int Start, int End)>? cuts)
    {
        var payload = packet.AsSpan(7);
        var kept = end;
        if (cuts is not null)
            foreach (var (start, stop) in cuts)
                kept -= stop - start;
        var result = new byte[7 + (kept + S2CLayout.IdBits + 7) / 8];
        packet.AsSpan(0, 7).CopyTo(result);
        var target = result.AsSpan(7);
        var cursor = 0;
        var next = 0;
        var at = 0;
        while (at < end)
        {
            if (cuts is not null && next < cuts.Count && cuts[next].Start == at)
            {
                at = cuts[next++].End;
                continue;
            }
            var stop = cuts is not null && next < cuts.Count ? Math.Min(end, cuts[next].Start) : end;
            for (; at < stop; at++, cursor++)
                if (((payload[at >> 3] >> (at & 7)) & 1) != 0)
                    target[cursor >> 3] |= (byte)(1 << (cursor & 7));
        }
        return result;
    }

    private void NoteParse(TimeSpan elapsed)
    {
        var ticks = Math.Max(0, elapsed.Ticks);
        var bucket = Math.Min(ParseBuckets - 1, 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)ticks));
        Interlocked.Increment(ref _parse[bucket]);
    }

    /// <summary>The upper bounds (µs) of the buckets that hold the median and the 99th percentile of the parse times.</summary>
    private (double P50, double P99) Percentiles()
    {
        long total = 0;
        for (var bucket = 0; bucket < ParseBuckets; bucket++)
            total += Volatile.Read(ref _parse[bucket]);
        if (total == 0)
            return (0, 0);
        double p50 = 0, p99 = 0;
        long seen = 0;
        for (var bucket = 0; bucket < ParseBuckets; bucket++)
        {
            var before = seen;
            seen += Volatile.Read(ref _parse[bucket]);
            var upper = (1L << bucket) / 10.0;
            if (before < (total + 1) / 2 && seen >= (total + 1) / 2)
                p50 = upper;
            if (before < Math.Ceiling(total * 0.99) && seen >= Math.Ceiling(total * 0.99))
                p99 = upper;
        }
        return (p50, p99);
    }
}
