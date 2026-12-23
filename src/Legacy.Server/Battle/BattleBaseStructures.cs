using System.Buffers.Binary;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>One base structure the client builds at the start of a melee battle.</summary>
public sealed record BattleBaseStructure(byte Slot, byte Base, int Kind, int Record, int Urn, int Tower, int ActionX,
    int ActionZ);

/// <summary>The base-structure templates of LoadData/0009/00000001.bin and the client's slot allocation.</summary>
public static class BattleBaseStructures
{
    public const int SetCount = 14;
    public const int RecordLength = 0x40;
    public const int UrnKind = 0x16;
    public const int TowerKind = 0x0E;
    public const int WallKind = 6;
    private const uint Placed = 0x20000;
    private const int CellSize = 5000;

    private sealed record Template(int Kind, float X, float Z);

    private static Template[][] _sets = [];
    private static int[][] _extraKinds = []; // 0400.bin: per map, the kinds of its records (-1 = none)

    public static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var root = Path.GetFullPath(clientRoot);
        var templates = Path.Combine(root, "LoadData", "0009", "00000001.bin");
        if (File.Exists(templates))
            Use(File.ReadAllBytes(templates));
        var extras = Path.Combine(root, "LoadData", "0002", "0400.bin");
        if (File.Exists(extras))
            UseExtras(File.ReadAllBytes(extras));
    }

    public static void Use(ReadOnlySpan<byte> file)
    {
        if (file.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0)
            throw new InvalidDataException("The structure templates do not start with version 0.");
        var sets = new Template[SetCount][];
        var at = 4;
        for (var set = 0; set < SetCount; set++)
        {
            at += 0x18 + 0x78;
            var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);
            at += 4;
            if (count < 0 || at + (long)count * RecordLength > file.Length)
                throw new InvalidDataException($"Structure template set {set} is truncated.");
            var records = new Template[count];
            for (var index = 0; index < count; index++)
            {
                var record = file.Slice(at + index * RecordLength, RecordLength);
                var kind = BinaryPrimitives.ReadInt32LittleEndian(record);
                var placed = (BinaryPrimitives.ReadUInt32LittleEndian(record[0x0C..]) & Placed) != 0;
                records[index] = new Template(placed ? kind : -1, BinaryPrimitives.ReadSingleLittleEndian(record[0x10..]),
                    BinaryPrimitives.ReadSingleLittleEndian(record[0x18..]));
            }
            sets[set] = records;
            at += count * RecordLength;
        }
        _sets = sets;
    }

    internal static void Unload() => _sets = [];

    /// <summary>0400.bin (CAPF, entry = map): u32, u32 count, count x (u32 kind, u32, u32, u32 n, n x 2 u16).</summary>
    public static void UseExtras(ReadOnlySpan<byte> container)
    {
        if (container.Length < 12 || !container[..4].SequenceEqual("CAPF"u8))
            throw new InvalidDataException("0400.bin is not a CAPF archive.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(container[8..]);
        var maps = new int[count][];
        for (var map = 0; map < count; map++)
        {
            var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(container[(12 + map * 8)..]);
            var entry = container[offset..];
            var records = Math.Min((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), 12);
            var kinds = new int[records];
            var at = 8;
            for (var index = 0; index < records; index++)
            {
                kinds[index] = BinaryPrimitives.ReadInt32LittleEndian(entry[at..]);
                at += 16 + 4 * BinaryPrimitives.ReadInt32LittleEndian(entry[(at + 12)..]);
            }
            maps[map] = kinds;
        }
        _extraKinds = maps;
    }

    public static int VariantOf(int rotation, int walls) =>
        (walls & ~(rotation is 1 or 3 ? 0xA0 : 0x50) & 0xF0) != 0 ? 1 : 0;

    /// <summary>The structures of a battle in the client's slot order.</summary>
    public static IReadOnlyList<BattleBaseStructure> Allocate(IReadOnlyList<BattleSceneObject> sceneObjects,
        IReadOnlyList<CampaignMeleeBase> bases, byte map)
    {
        ArgumentNullException.ThrowIfNull(sceneObjects);
        ArgumentNullException.ThrowIfNull(bases);
        var used = new bool[BattleSceneObjects.MaximumObjects];
        foreach (var item in sceneObjects)
            used[item.Index] = true;
        var result = new List<BattleBaseStructure>();
        int Next()
        {
            for (var slot = BattleSceneObjects.MaximumObjects - 1; slot >= 0; slot--)
                if (!used[slot])
                {
                    used[slot] = true;
                    return slot;
                }
            return -1;
        }
        foreach (var item in bases.Take(20))
        {
            if (item.Owner > 3 || _sets.Length != SetCount || item.Type > 6)
                continue;
            var records = _sets[item.Type * 2 + VariantOf(item.Rotation, item.Walls)];
            int urn = 0, tower = 0;
            for (var index = 0; index < records.Length; index++)
            {
                var record = records[index];
                if (record.Kind is -1 or 0x1A or 0x1B || record.Kind == WallKind && WallSkipped(record, item))
                    continue;
                var slot = Next();
                if (slot < 0)
                    return result;
                var (x, z) = Place(item, record);
                result.Add(new BattleBaseStructure((byte)slot, item.Index, record.Kind, index,
                    record.Kind == UrnKind && urn <= 3 ? urn : -1, record.Kind == TowerKind && tower <= 7 ? tower : -1,
                    (int)Math.Round(x / 2), (int)Math.Round(z / 2)));
                if (record.Kind == UrnKind) urn++;
                if (record.Kind == TowerKind) tower++;
            }
        }
        if (map < _extraKinds.Length)
            foreach (var kind in _extraKinds[map].Where(kind => kind != -1))
                Next();
        return result;
    }

    private static bool WallSkipped(Template record, CampaignMeleeBase item)
    {
        int side;
        if (record.Z < -4400f) side = 0;
        else if (record.X > 4400f) side = 1;
        else if (record.Z > -600f) side = 2;
        else if (record.X < 600f) side = 3;
        else return false;
        return (item.Walls & (1 << ((item.Rotation + side) & 3))) != 0;
    }

    private static (float X, float Z) Place(CampaignMeleeBase item, Template record)
    {
        var (cornerX, cornerZ) = (item.Rotation & 3) switch
        {
            0 => (item.CellX, item.CellZ + 1),
            1 => (item.CellX, item.CellZ),
            2 => (item.CellX + 1, item.CellZ),
            _ => (item.CellX + 1, item.CellZ + 1),
        };
        var (dx, dz) = (item.Rotation & 3) switch
        {
            0 => (record.X, record.Z),
            1 => (-record.Z, record.X),
            2 => (-record.X, -record.Z),
            _ => (record.Z, -record.X),
        };
        return (cornerX * CellSize + dx, cornerZ * CellSize + dz);
    }
}
