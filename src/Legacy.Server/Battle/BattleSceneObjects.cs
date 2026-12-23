using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// One scene object of a battle map: its object number (the record index), its kind and its authored place in action units.
/// </summary>
public sealed record BattleSceneObject(byte Index, int Kind, int ActionX, int ActionZ)
{
    /// <summary>The fire group of a Gunpowder Case (kind 20).</summary>
    public byte FireGroup { get; init; }
}

public static class BattleSceneObjects
{
    public const int MaximumObjects = 256;
    private const int MapCount = 21;
    private const int VariantCount = 8;
    private const int RecordLength = 24;

    private static byte[][] _entries = [];

    public static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var path = Path.Combine(Path.GetFullPath(clientRoot), "LoadData", "0002", "0300.bin");
        if (File.Exists(path))
            Use(File.ReadAllBytes(path));
    }

    public static void Use(ReadOnlySpan<byte> container)
    {
        if (container.Length < 12 || !container[..4].SequenceEqual("CAPF"u8))
            throw new InvalidDataException("The scene object table is not a CAPF archive.");
        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(container[8..]), MapCount * VariantCount);
        var entries = new byte[count][];
        for (var index = 0; index < count; index++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(container[(12 + index * 8)..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(container[(16 + index * 8)..]);
            entries[index] = offset + (long)length <= container.Length ? container.Slice((int)offset, (int)length).ToArray() : [];
        }
        _entries = entries;
    }

    public static IReadOnlyList<BattleSceneObject> Of(byte map, byte variant)
    {
        var index = map * VariantCount + variant;
        return map < MapCount && variant < VariantCount && index < _entries.Length ? Parse(_entries[index]) : [];
    }

    public static IReadOnlyList<BattleSceneObject> Parse(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < 8)
            return [];
        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), MaximumObjects);
        var objects = new List<BattleSceneObject>();
        for (var index = 0; index < count && 8 + (index + 1) * RecordLength <= entry.Length; index++)
        {
            var record = entry[(8 + index * RecordLength)..];
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(record);
            if (kind == uint.MaxValue)
                continue;
            var x = BinaryPrimitives.ReadSingleLittleEndian(record[8..]);
            var z = BinaryPrimitives.ReadSingleLittleEndian(record[16..]);
            objects.Add(new BattleSceneObject((byte)index, (int)kind, (int)Math.Clamp(x / 2, 0, 39999),
                (int)Math.Clamp(z / 2, 0, 39999)) { FireGroup = kind == ArenaMatch.GunpowderCaseKind ? record[4] : (byte)0 });
        }
        return objects;
    }
}
