using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// One barrier or stone of a battle map: its object number, its kind (36 or 37), its owner as LoadData gives it and its group.
/// </summary>
public sealed record BattleBoundary(byte Index, int Kind, byte Owner, byte Group);

/// <summary>
/// The barrier groups of LoadData/0002/0300.bin, the CAPF of <see cref="BattleSceneObjects"/> (entry map * 8 + variant; u32 1, u32 count,
/// records of 24 bytes: u32 kind, u32 flags, f32 x, y, z, rotation).
/// </summary>
public static class BattleBoundaries
{
    /// <summary>Scene kind 36, "Boundary": the barrier.</summary>
    public const int BarrierKind = 36;

    /// <summary>Scene kind 37, "Boundary Marker": the stone.</summary>
    public const int MarkerKind = 37;

    public const ushort MarkerHealth = 225;

    private const int MapCount = 21;
    private const int VariantCount = 8;
    private const int RecordLength = 24;

    private static IReadOnlyList<BattleBoundary>[] _entries = [];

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
        var entries = new IReadOnlyList<BattleBoundary>[count];
        for (var index = 0; index < count; index++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(container[(12 + index * 8)..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(container[(16 + index * 8)..]);
            entries[index] = offset + (long)length <= container.Length ? Parse(container.Slice((int)offset, (int)length)) : [];
        }
        _entries = entries;
    }

    /// <summary>
    /// How many map entries (map * 8 + variant) hold a barrier or a stone: 8 with the client's 0300.bin (map 19), 0 unloaded.
    /// </summary>
    public static int EntriesWithBarriers => _entries.Count(entry => entry.Count > 0);

    public static IReadOnlyList<BattleBoundary> Of(byte map, byte variant)
    {
        var entries = _entries;
        var index = map * VariantCount + variant;
        return map < MapCount && variant < VariantCount && index < entries.Length ? entries[index] : [];
    }

    public static IReadOnlyList<BattleBoundary> Parse(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < 8)
            return [];
        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), BattleSceneObjects.MaximumObjects);
        List<BattleBoundary>? found = null;
        for (var index = 0; index < count && 8 + (index + 1) * RecordLength <= entry.Length; index++)
        {
            var record = entry[(8 + index * RecordLength)..];
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(record);
            if (kind is not (BarrierKind or MarkerKind))
                continue;
            (found ??= []).Add(new BattleBoundary((byte)index, (int)kind, record[5], record[6]));
        }
        return found is null ? [] : found.ToArray();
    }
}
