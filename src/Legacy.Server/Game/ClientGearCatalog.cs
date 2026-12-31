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

    internal bool HasZGear { get; private init; }
    internal bool HasJpGear { get; private init; }

    private static ClientGearCatalog Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderLength)
            throw new InvalidDataException("The client gear catalog header is truncated.");
        var tableCount = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var tableKey = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        var recordCount = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        if (recordCount == 28703)
        {
            if (data.Length != HeaderLength + 28703 * RecordLength ||
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) !=
                    "CB9890C7EB498549E002D48131AD7A7AF41933CD4A36012A6DA4CE6617CA1FD1")
                throw new InvalidDataException("The wardrobe expansion does not match this build.");
            var baseTable = new byte[HeaderLength + ExpectedRecordCount * RecordLength];
            data[..HeaderLength].CopyTo(baseTable);
            BinaryPrimitives.WriteUInt32LittleEndian(baseTable.AsSpan(8), ExpectedRecordCount);
            var extras = new List<ClientGearDefinition>();
            int position = HeaderLength, last = -1;
            for (int offset = HeaderLength; offset < data.Length; offset += RecordLength)
            {
                var record = data.Slice(offset, RecordLength);
                var id = BinaryPrimitives.ReadUInt16LittleEndian(record[1..]);
                var group = record[0];
                if (id <= last || group >= GroupCount || id / 10_000 != group)
                    throw new InvalidDataException("Bad wardrobe catalog order or slot.");
                last = id;
                if (id < CategoryBlocks[group].FirstCatalogId + CategoryBlocks[group].Count)
                {
                    record.CopyTo(baseTable.AsSpan(position, RecordLength));
                    position += RecordLength;
                    continue;
                }
                var level = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
                var visual = BinaryPrimitives.ReadUInt32LittleEndian(record[20..]);

                if (record[3] > 2 || level > 11 || visual == 0 || visual > byte.MaxValue)
                    throw new InvalidDataException("Invalid wardrobe gear definition.");
                extras.Add(new ClientGearDefinition(id, (ClientGearCategory)group,
                    (ClientGearSex)record[3], (byte)visual, (byte)level));
            }
            if (position != baseTable.Length || extras.Count != 11639)
                throw new InvalidDataException("Unexpected wardrobe roster size.");
            var normal = Decode(baseTable);
            return new ClientGearCatalog(normal._definitions.Concat(extras).OrderBy(d => d.CatalogId).ToArray())
                { HasJpGear = true, HasZGear = true };
        }
        if (recordCount == 17950)
        {
            if (data.Length != HeaderLength + 17950 * RecordLength ||
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) !=
                    "F0AA2D02F49A61977056B1A76D8E9E96E99C5B65EB8DDA673DB67BF8D85109C2")
                throw new InvalidDataException("The wardrobe expansion does not match this build.");
            var baseTable = new byte[HeaderLength + ExpectedRecordCount * RecordLength];
            data[..HeaderLength].CopyTo(baseTable);
            BinaryPrimitives.WriteUInt32LittleEndian(baseTable.AsSpan(8), ExpectedRecordCount);
            var extras = new List<ClientGearDefinition>();
            int position = HeaderLength, last = -1;
            for (int offset = HeaderLength; offset < data.Length; offset += RecordLength)
            {
                var record = data.Slice(offset, RecordLength);
                var id = BinaryPrimitives.ReadUInt16LittleEndian(record[1..]);
                var group = record[0];
                if (id <= last || group >= GroupCount || id / 10_000 != group)
                    throw new InvalidDataException("Bad wardrobe catalog order or slot.");
                last = id;
                if (id < CategoryBlocks[group].FirstCatalogId + CategoryBlocks[group].Count)
                {
                    record.CopyTo(baseTable.AsSpan(position, RecordLength));
                    position += RecordLength;
                    continue;
                }
                var level = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
                var visual = BinaryPrimitives.ReadUInt32LittleEndian(record[20..]);
                ReadOnlySpan<int> limits = [241, 249, 204, 206, 140];
                if (record[3] > 2 || level > MaximumEnhancementLevel || visual == 0 || visual > limits[group])
                    throw new InvalidDataException("Invalid wardrobe gear definition.");
                extras.Add(new ClientGearDefinition(id, (ClientGearCategory)group,
                    (ClientGearSex)record[3], (byte)visual, (byte)level));
            }
            if (position != baseTable.Length || extras.Count != 886)
                throw new InvalidDataException("Unexpected wardrobe roster size.");
            var normal = Decode(baseTable);
            return new ClientGearCatalog(normal._definitions.Concat(extras).OrderBy(d => d.CatalogId).ToArray())
                { HasJpGear = true };
        }
        // Additive wardrobe test.
        if (tableCount == 1 && tableKey == 0 &&
            recordCount > ExpectedRecordCount && recordCount <= ExpectedRecordCount + 3)
        {
            if (data.Length != HeaderLength + recordCount * RecordLength)
                throw new InvalidDataException("Unexpected length for the wardrobe test.");
            var original = new byte[HeaderLength + ExpectedRecordCount * RecordLength];
            data[..HeaderLength].CopyTo(original);
            BinaryPrimitives.WriteUInt32LittleEndian(original.AsSpan(8), ExpectedRecordCount);
            var added = new List<ClientGearDefinition>();
            var dest = HeaderLength;
            var previousId = -1;
            var cape53 = 0;
            var cape69 = false;
            for (var pos = HeaderLength; pos < data.Length; pos += RecordLength)
            {
                var row = data.Slice(pos, RecordLength);
                var id = BinaryPrimitives.ReadUInt16LittleEndian(row[1..]);
                if (id <= previousId)
                    throw new InvalidDataException("The wardrobe test requires unique, sorted ids.");
                previousId = id;
                if (id is not (16069 or 40617 or 40637 or 40638))
                {
                    if (dest + RecordLength > original.Length)
                        throw new InvalidDataException("Unexpected entry in wardrobe test.");
                    row.CopyTo(original.AsSpan(dest, RecordLength));
                    dest += RecordLength;
                    continue;
                }
                var sex = row[3];
                var level = BinaryPrimitives.ReadUInt32LittleEndian(row[8..]);
                var visual = BinaryPrimitives.ReadUInt32LittleEndian(row[20..]);
                var valid = id switch
                {
                    16069 => row[0] == 1 && sex == 0 && visual == 58 && row[42] == 0,
                    40617 => row[0] == 4 && sex == 2 && visual == 69 && row[42] <= 13,
                    40637 => row[0] == 4 && sex == 0 && visual == 53 && row[42] == 4 && level == 0,
                    40638 => row[0] == 4 && sex == 1 && visual == 53 && row[42] == 4 && level == 0,
                    _ => false
                };
                if (!valid || level > MaximumEnhancementLevel)
                    throw new InvalidDataException($"Unexpected wardrobe test definition {id}.");
                if (id is 40637 or 40638) cape53++;
                if (id == 40617) cape69 = true;
                added.Add(new ClientGearDefinition(id, (ClientGearCategory)row[0],
                    (ClientGearSex)sex, (byte)visual, (byte)level));
            }
            if (dest != original.Length || cape53 == 1 || (cape53 != 0 && cape69))
                throw new InvalidDataException("Incomplete or conflicting wardrobe test.");
            var stock = Decode(original);
            foreach (var piece in added)
                if (stock._definitions.Any(d => d.Category == piece.Category &&
                    d.VisualSelector == piece.VisualSelector &&
                    (d.Sex == piece.Sex || d.Sex == ClientGearSex.Shared || piece.Sex == ClientGearSex.Shared)))
                    throw new InvalidDataException("A test appearance is already in use.");
            var all = stock._definitions.Concat(added).OrderBy(d => d.CatalogId).ToArray();
            return new ClientGearCatalog(all);
        }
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
