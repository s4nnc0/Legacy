using System.Buffers.Binary;

namespace Legacy.Server.Battle;

public sealed record ClientWeaponDefinition(
    ushort CatalogId,
    ushort ModelFamily,
    byte Rank,
    byte Category,
    uint Identity08,
    uint Identity12,
    uint Identity16,
    byte Availability = 1)
{
    public ushort DefinitionKey => checked((ushort)(10_000 + CatalogId));

    public bool IsReleased => Availability is 1 or 4;

    public byte[] BuildCharacterSelectionRecord()
    {
        const int recordLength = 63;
        const int definitionKeyOffset = 12;
        const int identity16Offset = 27;
        var record = new byte[recordLength];
        BinaryPrimitives.WriteUInt16BigEndian(record, ModelFamily);
        record[2] = Rank;
        record[3] = Category;
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), Identity08);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(8), Identity12);
        BinaryPrimitives.WriteUInt16BigEndian(
            record.AsSpan(definitionKeyOffset),
            DefinitionKey);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(identity16Offset), Identity16);
        return record;
    }
}

public enum ClientWeaponCatalogLayout
{
    Current,
    Later
}

public sealed class ClientWeaponCatalog
{
    public const int ArmoryStorageCapacity = 4;
    public const int ArmoryWireCapacity = 72;

    private const int TableIndex = 4;
    private const int LegacyTableCount = 25;
    private const int LegacyRecordCount = 558;
    private const int LegacyRecordLength = 35;
    private const int CurrentTableCount = 30;
    private const int CurrentRecordCount = 4317;
    private const int CurrentRecordLength = 28;
    private const int MaximumDefinition = 432;
    private readonly ClientWeaponDefinition?[] _definitions;

    public static ClientWeaponCatalog Empty { get; } = new(
        new ClientWeaponDefinition?[MaximumDefinition + 1],
        ClientWeaponCatalogLayout.Current);

    private ClientWeaponCatalog(
        ClientWeaponDefinition?[] definitions,
        ClientWeaponCatalogLayout layout)
    {
        _definitions = definitions;
        Layout = layout;
        IsEmpty = definitions.All(static definition => definition is null);
    }

    public ClientWeaponCatalogLayout Layout { get; }
    public bool IsEmpty { get; }

    public static ClientWeaponCatalog Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var loadData = Path.Combine(Path.GetFullPath(clientRoot), "LoadData");
        var candidates = new[]
        {
            Path.Combine(loadData, "0003", "0000.bin"),
            Path.Combine(loadData, "4003", "0000.bin")
        };
        var path = candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                "The installed client weapon database was not found.",
                candidates[0]);
        return Decode(File.ReadAllBytes(path));
    }

    public ClientWeaponDefinition GetRequired(ushort catalogId)
    {
        if (catalogId >= _definitions.Length || _definitions[catalogId] is not { } definition)
            throw new InvalidDataException($"Client weapon definition {catalogId} is unavailable.");
        return definition;
    }

    /// <summary>Any row of the catalog, released or not.</summary>
    public bool TryGet(ushort catalogId, out ClientWeaponDefinition definition)
    {
        if (catalogId < _definitions.Length && _definitions[catalogId] is { } candidate)
        {
            definition = candidate;
            return true;
        }
        definition = null!;
        return false;
    }

    public bool TryGetReleased(ushort catalogId, out ClientWeaponDefinition definition)
    {
        if (catalogId < _definitions.Length &&
            _definitions[catalogId] is { IsReleased: true } candidate)
        {
            definition = candidate;
            return true;
        }
        definition = null!;
        return false;
    }

    public IReadOnlyList<ClientWeaponDefinition> BuildArmoryInventory(
        IReadOnlyCollection<ushort> ownedCatalogIds,
        ushort equippedCatalogId)
    {
        ArgumentNullException.ThrowIfNull(ownedCatalogIds);
        var uniqueIds = new HashSet<ushort>(ownedCatalogIds);
        if (equippedCatalogId != 0)
            uniqueIds.Add(equippedCatalogId);
        var inventory = new List<ClientWeaponDefinition>(uniqueIds.Count);
        if (equippedCatalogId != 0)
        {
            if (!TryGetReleased(equippedCatalogId, out var equipped))
            {
                throw new InvalidDataException(
                    $"Equipped client weapon {equippedCatalogId} is unavailable or unreleased.");
            }
            inventory.Add(equipped);
            uniqueIds.Remove(equippedCatalogId);
        }
        foreach (var catalogId in uniqueIds.Order())
        {
            if (!TryGetReleased(catalogId, out var definition))
            {
                throw new InvalidDataException(
                    $"Owned client weapon {catalogId} is unavailable or unreleased.");
            }
            inventory.Add(definition);
        }
        if (inventory.Count > ArmoryStorageCapacity)
        {
            throw new InvalidDataException(
                $"The character owns {inventory.Count} weapons; the starter Legacy Armory stores " +
                $"{ArmoryStorageCapacity} weapons.");
        }
        return inventory;
    }

    private static ClientWeaponCatalog Decode(byte[] database)
    {
        if (database.Length < sizeof(int))
            throw new InvalidDataException("Client database header is truncated.");
        var tableCount = BinaryPrimitives.ReadInt32LittleEndian(database);
        if (tableCount is not (LegacyTableCount or CurrentTableCount))
            throw new InvalidDataException($"Unexpected client database table count {tableCount}.");
        var directoryLength = checked(sizeof(int) + tableCount * sizeof(int));
        if (database.Length < directoryLength)
            throw new InvalidDataException("Client database directory is truncated.");
        var relativeStart = BinaryPrimitives.ReadInt32LittleEndian(
            database.AsSpan(sizeof(int) + TableIndex * sizeof(int)));
        var relativeEnd = BinaryPrimitives.ReadInt32LittleEndian(
            database.AsSpan(sizeof(int) + (TableIndex + 1) * sizeof(int)));
        if (relativeStart < 0 || relativeEnd < relativeStart ||
            relativeEnd > database.Length - directoryLength)
        {
            throw new InvalidDataException("Client weapon-table range is invalid.");
        }
        var table = database.AsSpan(
            directoryLength + relativeStart,
            relativeEnd - relativeStart);
        return tableCount == CurrentTableCount
            ? DecodeCurrentTable(table)
            : DecodeLegacyTable(table);
    }

    private static ClientWeaponCatalog DecodeCurrentTable(ReadOnlySpan<byte> table)
    {
        ValidateTable(table, CurrentRecordCount, CurrentRecordLength);
        var definitions = new ClientWeaponDefinition?[MaximumDefinition + 1];
        for (var index = 1; index <= MaximumDefinition; index++)
        {
            var record = table.Slice(
                sizeof(int) + index * CurrentRecordLength,
                CurrentRecordLength);
            var definitionKey = BinaryPrimitives.ReadUInt16LittleEndian(record);
            var catalogId = definitionKey - 10_000;
            if (catalogId != index)
                throw new InvalidDataException(
                    $"Current client weapon row {index} has definition {definitionKey}.");
            definitions[index] = new ClientWeaponDefinition(
                checked((ushort)catalogId),
                BinaryPrimitives.ReadUInt16LittleEndian(record[2..]),
                record[4],
                record[5],
                BinaryPrimitives.ReadUInt32LittleEndian(record[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[16..]),
                record[27]);
        }
        return new ClientWeaponCatalog(definitions, ClientWeaponCatalogLayout.Later);
    }

    private static ClientWeaponCatalog DecodeLegacyTable(ReadOnlySpan<byte> table)
    {
        ValidateTable(table, LegacyRecordCount, LegacyRecordLength);
        var definitions = new ClientWeaponDefinition?[MaximumDefinition + 1];
        for (var index = 1; index <= MaximumDefinition; index++)
        {
            var record = table.Slice(
                sizeof(int) + index * LegacyRecordLength,
                LegacyRecordLength);
            var catalogId = BinaryPrimitives.ReadUInt16LittleEndian(record);
            if (catalogId != index)
                throw new InvalidDataException($"Client weapon row {index} has ID {catalogId}.");
            definitions[index] = new ClientWeaponDefinition(
                catalogId,
                BinaryPrimitives.ReadUInt16LittleEndian(record[2..]),
                record[4],
                record[5],
                BinaryPrimitives.ReadUInt32LittleEndian(record[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[16..]),
                record[27]);
        }
        return new ClientWeaponCatalog(definitions, ClientWeaponCatalogLayout.Current);
    }

    private static void ValidateTable(
        ReadOnlySpan<byte> table,
        int expectedRecordCount,
        int recordLength)
    {
        if (table.Length < sizeof(int) ||
            BinaryPrimitives.ReadInt32LittleEndian(table) != expectedRecordCount ||
            table.Length != sizeof(int) + expectedRecordCount * recordLength)
        {
            throw new InvalidDataException("Client weapon table has an unexpected layout.");
        }
    }
}
