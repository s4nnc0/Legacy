using System.Buffers.Binary;

namespace Legacy.Server.Game;

/// <summary>The Cooking recipes of the client.</summary>
public static class CookingRules
{
    public const int TableCount = 25;
    public const int RecipeTable = 24;
    public const int RecordLength = 51;
    public const int ExpectedRecipes = 36;

    private const int DirectoryEnd = 4 + TableCount * 4;
    private const int MaterialPlaces = 5;
    private const int IdOffset = 36, KindOffset = 46, RankOffset = 50;
    private const string Unread = "the client's recipe file was not read";

    private sealed record Table(int Recipes, IReadOnlySet<ushort> Materials, string Problem);

    private static volatile Table _table = new(0, new HashSet<ushort>(), Unread);

    /// <summary>True once the client's recipe table is taken (<see cref="Load(string)"/>).</summary>
    public static bool Loaded => _table.Recipes > 0;

    /// <summary>The items the recipes are made of (31 of the client's table; none while it is not taken).</summary>
    public static IReadOnlySet<ushort> Materials => _table.Materials;

    /// <summary>Why the table is not taken (empty once it is).</summary>
    public static string Problem => _table.Problem;

    /// <summary>
    /// Reads LoadData/4003/0000.bin below <paramref name="clientRoot"/>; a file that cannot be read leaves the table unread.
    /// </summary>
    public static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var path = Path.Combine(clientRoot, "LoadData", "4003", "0000.bin");
        Unload();
        byte[] file;
        try
        {
            if (!File.Exists(path))
            {
                _table = _table with { Problem = "LoadData/4003/0000.bin is missing" };
                return;
            }
            file = File.ReadAllBytes(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _table = _table with { Problem = $"LoadData/4003/0000.bin was not read ({failure.GetType().Name})" };
            return;
        }
        LoadTable(file);
    }

    /// <summary>Takes table 24 of <paramref name="file"/> when every record passes; otherwise leaves it unread.</summary>
    internal static bool LoadTable(ReadOnlySpan<byte> file)
    {
        Unload();
        var materials = new HashSet<ushort>();
        if (Read(file, materials) is { } problem)
        {
            _table = _table with { Problem = problem };
            return false;
        }
        _table = new Table(ExpectedRecipes, materials, "");
        return true;
    }

    public static void Unload() => _table = new Table(0, new HashSet<ushort>(), Unread);

    private static string? Read(ReadOnlySpan<byte> file, HashSet<ushort> materials)
    {
        if (file.Length < DirectoryEnd)
            return $"the recipe file has {file.Length} bytes, less than its directory of {TableCount} tables";
        var tables = BinaryPrimitives.ReadInt32LittleEndian(file);
        if (tables != TableCount)
            return $"the recipe file has {tables} tables, not {TableCount}";
        var start = BinaryPrimitives.ReadInt32LittleEndian(file[(4 + RecipeTable * 4)..]);
        if (start < 0 || (long)DirectoryEnd + start + 4 > file.Length)
            return $"table {RecipeTable} starts at {start}, outside the {file.Length - DirectoryEnd} bytes after the directory";
        var table = file[(DirectoryEnd + start)..];
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (count != ExpectedRecipes)
            return $"table {RecipeTable} holds {count} records, not {ExpectedRecipes}";
        if (table.Length != 4 + ExpectedRecipes * RecordLength)
            return $"table {RecipeTable} has {table.Length} bytes, not 4 + {ExpectedRecipes} × {RecordLength}";
        for (var index = 0; index < ExpectedRecipes; index++)
        {
            var record = table.Slice(4 + index * RecordLength, RecordLength);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(record[IdOffset..]);
            if (id != index + 1)
                return $"record {index} has the id {id}, not {index + 1}";
            if (record[KindOffset] is < 1 or > 12 || record[RankOffset] is < 1 or > 3)
                return $"recipe {id} has the kind {record[KindOffset]} and the rank {record[RankOffset]}";
            var free = false;
            for (var place = 0; place < MaterialPlaces; place++)
            {
                var item = BinaryPrimitives.ReadUInt16LittleEndian(record[(place * 4)..]);
                if (item == 0 ? place == 0 : free)
                    return $"recipe {id} has the material {item} at place {place}";
                free = item == 0;
                if (item != 0)
                    materials.Add(item);
            }
        }
        return materials.Count <= Cooking.MaximumMaterials ? null : $"the recipes use {materials.Count} materials, more than the client's {Cooking.MaximumMaterials}";
    }
}
