using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The S2C class-0x65 events the server builds, as the client reads them.</summary>
public static class S2CLayout
{
    public const int IdBits = 7;

    /// <summary>S2C 29: object 10 bits, then 44 bits, then nine 8-bit roles (0x80 ends the list).</summary>
    public const int GroupObjectBits = 10, GroupRolesOffset = 54, GroupRoleSlots = 9, GroupRoleBits = 8, NoRole = 0x80;

    /// <summary>S2C 32: the role at body bit 100.</summary>
    public const int SpawnRoleOffset = 100;

    /// <summary>S2C 32: the Life, 11 bits at body bit 16 (after participant 5, object 10, flag 1); 0 builds nothing.</summary>
    public const int SpawnLifeOffset = 16, SpawnLifeBits = 11;

    /// <summary>S2C 34: bit 0 of its last 2-bit field (body bit 159) sends the actor to its record.</summary>
    public const int FlaggedBit = 159;

    /// <summary>S2C 42: slot 6 bits, then the role in 8 bits (0x80 and above: no role).</summary>
    public const int ItemRoleOffset = 6;

    /// <summary>
    /// The highest object id the client's object table holds: S2C 29 reads its object with this maximum, so a wire object above it is this
    /// object.
    /// </summary>
    public const int LastObject = 0x2FF;

    /// <summary>The highest prototype (kind) index the client's kind table holds.</summary>
    public const int LastPrototype = 0x19A;

    public enum Kind : byte
    {
        /// <summary>No NPC role: no record is read.</summary>
        Plain,

        /// <summary>The role at body bit 0 (7 bits); an unbuilt record crashes the client.</summary>
        Crash,

        /// <summary>S2C 30: participant 5, role 7; crash class; the ownership bit is cleared.</summary>
        Handover,

        /// <summary>S2C 31: role 7; crash class; the ownership bit is set.</summary>
        Authorize,

        /// <summary>S2C 34: role 7; crash class only with its flag bit (<see cref="FlaggedBit"/>).</summary>
        Flagged,

        /// <summary>S2C 42: role 8 at <see cref="ItemRoleOffset"/>; crash class below 0x80.</summary>
        Item,

        /// <summary>S2C 28 (80, 94): record 0; crash class while record 0 is unbuilt.</summary>
        RecordZero,

        /// <summary>The role at body bit 0 (S2C 2: 8 bits, 0x80 none); the handler tests the record's state.</summary>
        Safe,

        /// <summary>S2C 7: safe; a record in use goes to state 2.</summary>
        Defeat,

        /// <summary>S2C 33: safe; a record in use goes to state 0 (free), its +4 stays.</summary>
        Release,

        /// <summary>S2C 29: builds the records of its roles (state 1, owned) when its object is valid.</summary>
        Group,

        /// <summary>S2C 32: builds the record of its role (state 1, not owned) when its Life is not 0.</summary>
        Spawn,
    }

    private static readonly short[] Lengths = BuildLengths();
    private static readonly Kind[] Kinds = BuildKinds();
    private static readonly ConcurrentDictionary<int, FrozenSet<ushort>?> Valid = new();
    private static string? _layoutFile;

    private static short[] BuildLengths()
    {
        var lengths = new short[128];
        Array.Fill(lengths, (short)-1);
        (int Id, short Bits)[] known =
        [
            (1, 18), (2, 15), (3, 26), (4, 39), (5, 10), (6, 29), (7, 14), (8, 19), (10, 71), (15, 20), (16, 27), (17, 16),
            (19, 15), (22, 151), (23, 23), (25, 13), (27, 14), (28, 27), (29, 133), (30, 19), (31, 14), (32, 114), (33, 14),
            (34, 168), (35, 120), (36, 38), (37, 25), (38, 24), (39, 37), (40, 16), (41, 46), (42, 24), (43, 7), (46, 25),
            (47, 25), (49, 18), (50, 2512), (51, 120), (55, 72), (56, 16), (57, 21), (58, 27), (59, 16), (60, 12), (61, 16), (63, 17), (64, 7), (68, 46), (72, 7),
            (73, 7), (87, 17), (88, 17), (90, 7),
            // S2C 20: the object, 10 bits.
            (20, 17),
            // S2C 9: the object 10, x 16 and z 16.
            (9, 49),
        ];
        foreach (var (id, bits) in known)
            lengths[id] = bits;
        return lengths;
    }

    private static Kind[] BuildKinds()
    {
        var kinds = new Kind[128];
        foreach (var id in new[] { 10, 36, 37, 38, 40, 91 })
            kinds[id] = Kind.Crash;
        kinds[30] = Kind.Handover;
        kinds[31] = Kind.Authorize;
        kinds[34] = Kind.Flagged;
        kinds[42] = Kind.Item;
        foreach (var id in new[] { 28, 80, 94 })
            kinds[id] = Kind.RecordZero;
        foreach (var id in new[] { 2, 35, 39, 51, 55, 66 })
            kinds[id] = Kind.Safe;
        kinds[7] = Kind.Defeat;
        kinds[33] = Kind.Release;
        kinds[29] = Kind.Group;
        kinds[32] = Kind.Spawn;
        return kinds;
    }

    /// <summary>The event's length in bits, its 7-bit id included; −1 for an id the server never builds.</summary>
    public static int LengthOf(int id) => (uint)id < 128 ? Lengths[id] : -1;

    public static Kind KindOf(int id) => (uint)id < 128 ? Kinds[id] : Kind.Plain;

    /// <summary>Every id with a length.</summary>
    public static IReadOnlyList<int> Ids { get; } = [.. Enumerable.Range(1, 127).Where(id => Lengths[id] >= 0)];

    /// <summary>The tops of the team 0, team 1 and neutral object ranges.</summary>
    public static readonly ushort[] GarrisonTops = [255, 511, 767];

    /// <summary>A base's garrison takes objects from its owner's top down to top − 89.</summary>
    public const int GarrisonWindow = 90;

    /// <summary>The entries of 0100.bin the server's melee layouts hold (map × 8 + variant, 21 maps × 8 variants).</summary>
    public const int MeleeEntries = CampaignMeleeLayouts.MapCount * CampaignMeleeLayouts.VariantCount;

    public static int EntryOf(byte mode, byte map, byte variant, ushort task, byte meleeType, byte campaignType)
    {
        var low = variant & 7;
        if (mode is 0 or 1 or 3 or 5 or 6 or 7 or 16 or 18 or 19)
            return map * 8 + low;
        if (mode is >= 9 and <= 13)
            return task + 0xA7;
        if (mode == 17)
            return map * 8 + low + 0x304;
        if (mode == 15)
            return map * 8 + 0x3AC;
        if (mode == 21 || meleeType == 9 || campaignType == 9)
            return map * 8 + low + 0x454;
        return -1;
    }

    public static void UseLayoutFile(string path)
    {
        if (Interlocked.Exchange(ref _layoutFile, path) != path)
            Valid.Clear();
    }

    public static FrozenSet<ushort>? ValidObjects(int entry) => entry < 0 ? null : Valid.GetOrAdd(entry, static index =>
        Rows(index) is not { } objects ? null : objects.Count == 0 ? FrozenSet<ushort>.Empty
            : objects.Where(item => item.ObjectId <= LastObject && item.Prototype <= LastPrototype).Select(item => item.ObjectId)
                    .Concat(GarrisonTops.SelectMany(top => Enumerable.Range(top - GarrisonWindow + 1, GarrisonWindow).Select(id => (ushort)id)))
                    .ToFrozenSet());

    /// <summary>
    /// The objects of map × 8 + variant (configuration wire 17 and 26 of a melee mode); empty when the server holds no such entry.
    /// </summary>
    public static FrozenSet<ushort> ValidObjects(byte map, byte variant) =>
        map < CampaignMeleeLayouts.MapCount && variant < CampaignMeleeLayouts.VariantCount
            ? ValidObjects(map * CampaignMeleeLayouts.VariantCount + variant) ?? FrozenSet<ushort>.Empty
            : FrozenSet<ushort>.Empty;

    /// <summary>The rows of an entry: the server's melee layouts below <see cref="MeleeEntries"/>, the client's file past them.</summary>
    private static List<(ushort ObjectId, ushort Prototype)>? Rows(int entry)
    {
        if (entry < MeleeEntries)
            return CampaignRoomProtocol.Layouts.TryGetObjects((byte)(entry / CampaignMeleeLayouts.VariantCount),
                (byte)(entry % CampaignMeleeLayouts.VariantCount), out var objects)
                ? [.. objects.Select(item => (item.ObjectId, item.Prototype))]
                : null;
        if (Volatile.Read(ref _layoutFile) is not { } file)
            return null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[12];
            stream.ReadExactly(head);
            if (!head[..4].SequenceEqual("CAPF"u8) || (uint)entry >= BinaryPrimitives.ReadUInt32LittleEndian(head[8..]))
                return null;
            stream.Position = 12 + (long)entry * 8;
            stream.ReadExactly(head[..8]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(head);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (offset + (long)length > stream.Length)
                return null;
            var bytes = new byte[length];
            stream.Position = offset;
            stream.ReadExactly(bytes);
            // Team sections, each a row count and rows of 22 bytes: u16 object, u16 prototype (as CampaignMeleeLayouts.TryGetObjects).
            var rows = new List<(ushort ObjectId, ushort Prototype)>();
            for (var at = 0; at < bytes.Length;)
            {
                var count = bytes[at];
                if (at + 1 + count * CampaignMeleeLayouts.RowLength > bytes.Length)
                    return null;
                for (var row = 0; row < count; row++)
                {
                    var fields = bytes.AsSpan(at + 1 + row * CampaignMeleeLayouts.RowLength);
                    rows.Add((BinaryPrimitives.ReadUInt16LittleEndian(fields), BinaryPrimitives.ReadUInt16LittleEndian(fields[2..])));
                }
                at += 1 + count * CampaignMeleeLayouts.RowLength;
            }
            return rows;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static uint Bits(ReadOnlySpan<byte> source, int offset, int count)
    {
        uint value = 0;
        for (var index = 0; index < count; index++)
        {
            var bit = offset + index;
            if (((source[bit >> 3] >> (bit & 7)) & 1) != 0)
                value |= 1u << index;
        }
        return value;
    }

    /// <summary>The events of a class-0x65 payload with their bit positions: (id, start bit), ending at id 0.</summary>
    public static bool TryRead(ReadOnlySpan<byte> payload, List<(int Id, int Start)> events, out int end)
    {
        var total = payload.Length * 8;
        var cursor = 0;
        while (total - cursor >= IdBits)
        {
            var id = (int)Bits(payload, cursor, IdBits);
            if (id == 0)
            {
                end = cursor;
                return true;
            }
            var length = LengthOf(id);
            if (length < 0 || cursor + length > total)
            {
                end = cursor;
                return false;
            }
            events.Add((id, cursor));
            cursor += length;
        }
        end = cursor;
        return false;
    }
}
