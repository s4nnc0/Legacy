using System.Buffers.Binary;

namespace Legacy.Server.Game;

public enum ClientGearCategory : byte
{
    Head,
    Torso,
    Arms,
    Legs,
    Cape
}

public enum ClientGearSex : byte
{
    Male,
    Female,
    Shared
}

public readonly record struct ClientGearDefinition(
    ushort CatalogId,
    ClientGearCategory Category,
    ClientGearSex Sex,
    byte VisualSelector,
    byte EnhancementLevel = 0);

public sealed class ClientGearCatalog
{
    public const int GroupCount = 5;
    public const int RowsPerGroup = 90;

    private const int HeaderLength = 12;
    private const int RecordLength = 45;
    private const int ExpectedRecordCount = 17_064;
    private const uint MaximumEnhancementLevel = 10;
    private static readonly CategoryBlock[] CategoryBlocks =
    [
        new(ClientGearCategory.Head, 0, 5_749),
        new(ClientGearCategory.Torso, 10_000, 5_396),
        new(ClientGearCategory.Arms, 20_000, 2_799),
        new(ClientGearCategory.Legs, 30_000, 2_950),
        new(ClientGearCategory.Cape, 40_000, 170)
    ];

    private readonly ClientGearDefinition[] _definitions;

    private ClientGearCatalog(ClientGearDefinition[] definitions)
        => _definitions = definitions;

    public static ClientGearCatalog Empty { get; } = new([]);

    public bool IsEmpty => _definitions.Length == 0;

    /// <summary>Whether a player of this gender can show the piece in this slot, at any enhancement level.</summary>
    public bool IsWearable(ushort catalogId, ClientGearCategory category, byte characterGender)
        => TryGet(catalogId, out var definition) &&
           definition.VisualSelector != 0 &&
           definition.Category == category &&
           (definition.Sex == (ClientGearSex)characterGender || definition.Sex == ClientGearSex.Shared);

    public static ClientGearCatalog Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var path = Path.Combine(
            Path.GetFullPath(clientRoot),
            "LoadData",
            "4003",
            "0002.bin");
        if (!File.Exists(path))
            throw new FileNotFoundException("The client gear catalog was not found.", path);
        return Decode(File.ReadAllBytes(path));
    }

    public ushort[][] BuildInventoryRows(
        byte characterGender,
        IReadOnlyList<ushort> equippedIds)
    {
        if (characterGender > (byte)ClientGearSex.Female)
            throw new ArgumentOutOfRangeException(nameof(characterGender));
        ArgumentNullException.ThrowIfNull(equippedIds);
        if (equippedIds.Count != GroupCount)
            throw new ArgumentException("Five equipped gear IDs are required.", nameof(equippedIds));

        var rows = new ushort[GroupCount][];
        for (var group = 0; group < GroupCount; group++)
        {
            var category = (ClientGearCategory)group;
            var selected = new List<ushort>(RowsPerGroup);
            var equippedId = equippedIds[group];
            if (equippedId != 0 &&
                TryGet(equippedId, out var equipped) &&
                IsAllowed(equipped, category, characterGender))
            {
                selected.Add(equipped.CatalogId);
            }

            foreach (var definition in _definitions)
            {
                if (selected.Count == RowsPerGroup)
                    break;
                if (!IsAllowed(definition, category, characterGender) ||
                    definition.CatalogId == equippedId)
                {
                    continue;
                }
                selected.Add(definition.CatalogId);
            }
            rows[group] = selected.ToArray();
        }
        return rows;
    }

    public bool IsAllowed(
        ushort catalogId,
        ClientGearCategory category,
        byte characterGender)
        => TryGet(catalogId, out var definition) &&
           IsAllowed(definition, category, characterGender);

    private bool TryGet(ushort catalogId, out ClientGearDefinition definition)
    {
        var low = 0;
        var high = _definitions.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var candidate = _definitions[middle];
            if (candidate.CatalogId == catalogId)
            {
                definition = candidate;
                return true;
            }
            if (candidate.CatalogId < catalogId)
                low = middle + 1;
            else
                high = middle - 1;
        }
        definition = default;
        return false;
    }

    private static bool IsAllowed(
        ClientGearDefinition definition,
        ClientGearCategory category,
        byte characterGender)
        => definition.CatalogId != 0 &&
           definition.VisualSelector != 0 &&
           definition.EnhancementLevel == 0 &&
           definition.Category == category &&
           (definition.Sex == (ClientGearSex)characterGender ||
            definition.Sex == ClientGearSex.Shared);

    private static ClientGearCatalog Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderLength)
            throw new InvalidDataException("The client gear catalog header is truncated.");
        var tableCount = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var tableKey = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var recordCount = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        if (tableCount != 1 || tableKey != 0 || recordCount != ExpectedRecordCount)
        {
            throw new InvalidDataException(
                $"Unexpected client gear catalog header {tableCount}/{tableKey}/{recordCount}.");
        }
        var expectedLength = checked(HeaderLength + ExpectedRecordCount * RecordLength);
        if (data.Length != expectedLength)
        {
            throw new InvalidDataException(
                $"The client gear catalog is {data.Length} bytes; expected {expectedLength}.");
        }

        var definitions = new ClientGearDefinition[ExpectedRecordCount];
        var recordIndex = 0;
        foreach (var block in CategoryBlocks)
        {
            for (var offset = 0; offset < block.Count; offset++, recordIndex++)
            {
                var record = data.Slice(
                    HeaderLength + recordIndex * RecordLength,
                    RecordLength);
                var catalogId = BinaryPrimitives.ReadUInt16LittleEndian(record[1..]);
                var expectedId = checked((ushort)(block.FirstCatalogId + offset));
                var sex = record[3];
                var enhancement = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
                var visual = BinaryPrimitives.ReadUInt32LittleEndian(record[20..]);
                if (record[0] != (byte)block.Category || catalogId != expectedId)
                {
                    throw new InvalidDataException(
                        $"Client gear row {recordIndex} has an invalid category or ID.");
                }
                if (sex > (byte)ClientGearSex.Shared ||
                    enhancement > MaximumEnhancementLevel ||
                    visual > byte.MaxValue)
                {
                    throw new InvalidDataException(
                        $"Client gear row {recordIndex} has an invalid sex, enhancement, " +
                        "or visual selector.");
                }
                definitions[recordIndex] = new ClientGearDefinition(
                    catalogId,
                    block.Category,
                    (ClientGearSex)sex,
                    (byte)visual,
                    (byte)enhancement);
            }
        }
        if (recordIndex != ExpectedRecordCount)
            throw new InvalidOperationException("The client gear category layout is inconsistent.");
        return new ClientGearCatalog(definitions);
    }

    private readonly record struct CategoryBlock(
        ClientGearCategory Category,
        int FirstCatalogId,
        int Count);
}
