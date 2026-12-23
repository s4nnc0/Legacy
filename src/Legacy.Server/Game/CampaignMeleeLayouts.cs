using System.Buffers.Binary;

namespace Legacy.Server.Game;

/// <summary>An authored object of a melee layout: object id, prototype, position (authored units), heading 0..7, team section.</summary>
public sealed record CampaignMeleeObject(ushort ObjectId, ushort Prototype, ushort X, ushort Z, byte Heading, byte Team)
{
    public bool Placeholder { get; init; }

    /// <summary>Row u16 at 15: the object this one follows — itself for a leader, the officer for soldiers.</summary>
    public ushort Leader { get; init; }
}

public sealed record CampaignMeleeBase(byte Index, int CellX, int CellZ, int Rotation, int Walls, int Side, int Kind,
    int Affinity, int Extra)
{
    public byte Owner => Side switch { 2 or 4 => 1, 3 or 5 => 2, _ => 3 };

    public byte Type => AssignedType ?? Side switch { 0 => 0, 4 or 5 => 5, _ => (byte)Math.Clamp(Kind + 1, 1, 4) };

    /// <summary>The type drawn for this battle (<see cref="Battle.BattleBaseElements.DrawTypes"/>), or null for Kind + 1.</summary>
    public byte? AssignedType { get; init; }

    public bool IsSupply => Type == 5;
    public bool IsFake => Type == 0;

    /// <summary>Authored centre of the cell: (cell * 5000 + 2500) * 0.01.</summary>
    public int CentreX => CellX * 50 + 25;
    public int CentreZ => CellZ * 50 + 25;
}

/// <summary>
/// A packed prototype of LoadData/0002/00000004.bin (u16 count 411, rows of 15 bytes: u16 id, u16 base health, u16 leader model, u16
/// subordinate model, u8 group size, u8 type...).
/// </summary>
public sealed record CampaignMeleePrototype(ushort Id, ushort BaseHealth, byte GroupSize, byte Type);

/// <summary>
/// The authored melee layouts of LoadData/0002/0100.bin (CAPF: "CAPF", u32 0, u32 count, count x (u32 offset, u32 length)).
/// </summary>
public sealed class CampaignMeleeLayouts
{
    public const int MapCount = 21; // LoadData/0009/400MM000.bin exist for maps 0..20
    public const int VariantCount = 8; // Table 8, 311..318: the eight melee types
    public const int RowLength = 22;
    public const ushort FirstParticipantPrototype = 230; // Team 0, section 0
    public const ushort FirstEnemyParticipantPrototype = 243; // Team 1, section 1

    public const int PrototypeRowLength = 15;

    public const int BaseLength = 32;
    public const int MaximumBases = 20;

    private readonly byte[][] _entries;
    private readonly Dictionary<ushort, CampaignMeleePrototype> _prototypes;
    private byte[][] _bases = [];

    private CampaignMeleeLayouts(byte[][] entries, Dictionary<ushort, CampaignMeleePrototype> prototypes)
    {
        _entries = entries;
        _prototypes = prototypes;
    }

    public static CampaignMeleeLayouts Empty { get; } = new([], []);

    public static CampaignMeleeLayouts Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var loadData = Path.Combine(Path.GetFullPath(clientRoot), "LoadData", "0002");
        global::Legacy.Server.Battle.S2CLayout.UseLayoutFile(Path.Combine(loadData, "0100.bin"));
        var layouts = FromContainer(File.ReadAllBytes(Path.Combine(loadData, "0100.bin")),
            File.ReadAllBytes(Path.Combine(loadData, "00000004.bin")));
        var bases = Path.Combine(Path.GetFullPath(clientRoot), "LoadData", "4002", "0200.bin");
        return File.Exists(bases) ? layouts.WithBases(File.ReadAllBytes(bases)) : layouts;
    }

    /// <summary>
    /// The base table (CAPF, the same map * 8 + variant entries): entry byte 4 = count (at most 20), then count bases of eight u32 from
    /// byte 8.
    /// </summary>
    public CampaignMeleeLayouts WithBases(ReadOnlySpan<byte> container)
    {
        if (container.Length < 12 || !container[..4].SequenceEqual("CAPF"u8))
            throw new InvalidDataException("The base table is not a CAPF archive.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(container[8..]);
        var wanted = MapCount * VariantCount;
        if (count < wanted || 12 + (long)count * 8 > container.Length)
            throw new InvalidDataException("The base table is too small.");
        var entries = new byte[wanted][];
        for (var index = 0; index < wanted; index++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(container[(12 + index * 8)..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(container[(16 + index * 8)..]);
            if (offset + (long)length > container.Length)
                throw new InvalidDataException($"Base entry {index} is out of bounds.");
            entries[index] = container.Slice((int)offset, (int)length).ToArray();
        }
        var copy = new CampaignMeleeLayouts(_entries, _prototypes) { _bases = entries };
        return copy;
    }

    public bool TryGetBases(byte map, byte variant, out IReadOnlyList<CampaignMeleeBase> bases)
    {
        bases = [];
        var index = map * VariantCount + variant;
        if (map >= MapCount || variant >= VariantCount || index >= _bases.Length)
            return false;
        var entry = _bases[index];
        if (entry.Length < 8)
            return false;
        var count = Math.Min((int)entry[4], MaximumBases);
        if (8 + count * BaseLength > entry.Length)
            return false;
        var list = new List<CampaignMeleeBase>(count);
        for (var item = 0; item < count; item++)
        {
            var values = new int[8];
            for (var field = 0; field < values.Length; field++)
                values[field] = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(8 + item * BaseLength + field * 4));
            list.Add(new CampaignMeleeBase((byte)item, values[0], values[1], values[2], values[3], values[4], values[5],
                values[6], values[7]));
        }
        bases = list;
        return true;
    }

    public static CampaignMeleeLayouts FromContainer(ReadOnlySpan<byte> container, ReadOnlySpan<byte> prototypes = default)
    {
        if (container.Length < 12 || !container[..4].SequenceEqual("CAPF"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(container[4..]) != 0)
            throw new InvalidDataException("The melee layout container is not a CAPF archive.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(container[8..]);
        var wanted = MapCount * VariantCount;
        if (count < wanted || 12 + (long)count * 8 > container.Length)
            throw new InvalidDataException("The melee layout container is too small.");
        var entries = new byte[wanted][];
        for (var index = 0; index < wanted; index++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(container[(12 + index * 8)..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(container[(16 + index * 8)..]);
            if (offset + (long)length > container.Length)
                throw new InvalidDataException($"Melee layout {index} is out of bounds.");
            entries[index] = container.Slice((int)offset, (int)length).ToArray();
        }
        return new CampaignMeleeLayouts(entries, ReadPrototypes(prototypes));
    }

    private static Dictionary<ushort, CampaignMeleePrototype> ReadPrototypes(ReadOnlySpan<byte> table)
    {
        var prototypes = new Dictionary<ushort, CampaignMeleePrototype>();
        if (table.IsEmpty)
            return prototypes;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(table);
        if (table.Length < 2 + count * PrototypeRowLength)
            throw new InvalidDataException("The prototype table is truncated.");
        for (var index = 0; index < count; index++)
        {
            var row = table.Slice(2 + index * PrototypeRowLength, PrototypeRowLength);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(row);
            prototypes[id] = new CampaignMeleePrototype(id, BinaryPrimitives.ReadUInt16LittleEndian(row[2..]), row[8], row[9]);
        }
        return prototypes;
    }

    public bool TryGetPrototype(ushort id, out CampaignMeleePrototype prototype) =>
        _prototypes.TryGetValue(id, out prototype!);

    public bool TryGetObjects(byte map, byte variant, out IReadOnlyList<CampaignMeleeObject> objects)
    {
        objects = [];
        var index = map * VariantCount + variant;
        if (map >= MapCount || variant >= VariantCount || index >= _entries.Length)
            return false;
        var entry = _entries[index];
        var rows = new List<CampaignMeleeObject>();
        var at = 0;
        for (var team = 0; at < entry.Length; team++)
        {
            var count = entry[at];
            if (at + 1 + count * RowLength > entry.Length)
                return false;
            for (var row = 0; row < count; row++)
            {
                var fields = entry.AsSpan(at + 1 + row * RowLength);
                rows.Add(new CampaignMeleeObject(
                    BinaryPrimitives.ReadUInt16LittleEndian(fields),
                    BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(fields[4..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(fields[6..]),
                    (byte)BinaryPrimitives.ReadUInt16LittleEndian(fields[8..]),
                    (byte)team)
                {
                    Leader = BinaryPrimitives.ReadUInt16LittleEndian(fields[15..]),
                    Placeholder = fields[18] != 0,
                });
            }
            at += 1 + count * RowLength;
        }
        objects = rows;
        return true;
    }

    /// <summary>The authored object bound to a participant slot (0..3) of a team.</summary>
    public bool TryGetParticipant(byte map, byte variant, int team, int slot, out CampaignMeleeObject participant)
    {
        participant = null!;
        if (team is not (0 or 1) || slot is < 0 or > 3 || !TryGetObjects(map, variant, out var objects))
            return false;
        var prototype = (ushort)((team == 0 ? FirstParticipantPrototype : FirstEnemyParticipantPrototype) + slot);
        participant = objects.FirstOrDefault(item => item.Team == team && item.Prototype == prototype)!;
        return participant is not null;
    }
}
