using System.Buffers.Binary;

namespace Legacy.Server.Game;

/// <summary>The recipes of the House Loom's Sew.</summary>
public static class LoomSewRules
{
    public const int TableCount = 25;
    public const int RecipeTable = 14;
    public const int RecordLength = 11;
    public const int ExpectedRecipes = 2089;

    /// <summary>The cloths: Wuhuan, Xianbei, Xiongnu, Xiqiang, Shanyue, Nanman and Wuling Cloth.</summary>
    public const ushort FirstCloth = 178, LastCloth = 184;

    /// <summary>The kind of a cloth and a base piece.</summary>
    public const byte ClothAndBase = 0;

    private const int DirectoryEnd = 4 + TableCount * 4;
    private const int GearHeaderLength = 12;
    private const int GearRecordLength = 45;

    /// <summary>A record of table 14.</summary>
    public readonly record struct Recipe(ushort Key, ushort Material, ushort Base, ushort Product, byte Eight, byte Nine, byte Kind);

    /// <summary>What the Sew reads of a gear piece in LoadData/4003/0002.bin.</summary>
    internal readonly record struct Piece(byte Part, byte Sex, byte Enhancement, uint Visual, byte DefaultColour, byte SetColour, byte Element);

    private static Recipe[] _recipes = [];
    private static Dictionary<ushort, Piece> _pieces = [];

    /// <summary>True once the client's recipe file is taken (<see cref="Load(string)"/>).</summary>
    public static bool Loaded => _recipes.Length > 0;

    /// <summary>The records of table 14 taken (2089), and those of a cloth and a base piece (kind 0).</summary>
    public static int Recipes => _recipes.Length;

    public static int ClothRecipes { get; private set; }

    /// <summary>Why the table is not taken (empty once it is).</summary>
    public static string Problem { get; private set; } = "the client's recipe file was not read";

    /// <summary>Every record of table 14 in key order (empty while not taken).</summary>
    internal static IReadOnlyList<Recipe> All => _recipes;

    public static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var recipes = Path.Combine(clientRoot, "LoadData", "4003", "0000.bin");
        var gear = Path.Combine(clientRoot, "LoadData", "4003", "0002.bin");
        if (!File.Exists(recipes) || !File.Exists(gear))
        {
            Unload();
            Problem = "LoadData/4003/0000.bin or LoadData/4003/0002.bin is missing";
            return;
        }
        LoadTables(File.ReadAllBytes(recipes), File.ReadAllBytes(gear), LoomRules.Catalog);
    }

    /// <summary>Takes table 14 of <paramref name="recipeFile"/> when every record passes; otherwise leaves it unread.</summary>
    internal static bool LoadTables(ReadOnlySpan<byte> recipeFile, ReadOnlySpan<byte> gearFile, ClientGearCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Unload();
        var problem = Read(recipeFile, gearFile, catalog, out var recipes, out var pieces, out var clothRecipes);
        if (problem is not null)
        {
            Problem = problem;
            return false;
        }
        _pieces = pieces;
        ClothRecipes = clothRecipes;
        Problem = "";
        _recipes = recipes;
        return true;
    }

    public static void Unload()
    {
        _recipes = [];
        _pieces = [];
        ClothRecipes = 0;
        Problem = "the client's recipe file was not read";
    }

    /// <summary>The record of a key (1..2089); false for any other key or while the table is not taken.</summary>
    public static bool TryGet(ushort key, out Recipe recipe)
    {
        var recipes = _recipes;
        if (key >= 1 && key <= recipes.Length)
        {
            recipe = recipes[key - 1];
            return true;
        }
        recipe = default;
        return false;
    }

    /// <summary>A base piece's or a product's facts (only the pieces of kind-0 records are kept).</summary>
    internal static Piece PieceOf(ushort id) => _pieces.TryGetValue(id, out var piece) ? piece : default;

    private static string? Read(ReadOnlySpan<byte> file, ReadOnlySpan<byte> gear, ClientGearCatalog catalog, out Recipe[] recipes,
        out Dictionary<ushort, Piece> pieces, out int clothRecipes)
    {
        recipes = [];
        pieces = [];
        clothRecipes = 0;
        if (file.Length < DirectoryEnd)
            return $"the recipe file has {file.Length} bytes, less than its directory of {TableCount} tables";
        var tables = BinaryPrimitives.ReadInt32LittleEndian(file);
        if (tables != TableCount)
            return $"the recipe file has {tables} tables, not {TableCount}";
        var start = BinaryPrimitives.ReadInt32LittleEndian(file[(4 + RecipeTable * 4)..]);
        var end = BinaryPrimitives.ReadInt32LittleEndian(file[(4 + (RecipeTable + 1) * 4)..]);
        if (start < 0 || end < start || (long)DirectoryEnd + end > file.Length)
            return $"table {RecipeTable} lies at {start}..{end}, outside the {file.Length - DirectoryEnd} bytes after the directory";
        var table = file.Slice(DirectoryEnd + start, end - start);
        if (table.Length < 4)
            return $"table {RecipeTable} has {table.Length} bytes";
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (count != ExpectedRecipes)
            return $"table {RecipeTable} holds {count} records, not {ExpectedRecipes}";
        if (table.Length != 4 + (long)count * RecordLength)
            return $"table {RecipeTable} has {table.Length} bytes, not 4 + {count} × {RecordLength}";
        var catalogPieces = ReadGear(gear, out var gearProblem);
        if (catalogPieces is null)
            return gearProblem;
        var read = new Recipe[count];
        var visuals = new Dictionary<(byte Part, byte Sex, uint Visual), ushort>();
        var kept = new Dictionary<ushort, Piece>();
        var cloth = 0;
        for (var index = 0; index < read.Length; index++)
        {
            var at = table.Slice(4 + index * RecordLength, RecordLength);
            var recipe = new Recipe(BinaryPrimitives.ReadUInt16LittleEndian(at), BinaryPrimitives.ReadUInt16LittleEndian(at[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(at[4..]), BinaryPrimitives.ReadUInt16LittleEndian(at[6..]), at[8], at[9], at[10]);
            if (recipe.Key != index + 1)
                return $"record {index} has the key {recipe.Key}, not {index + 1}";
            read[index] = recipe;
            if (recipe.Kind != ClothAndBase)
                continue;
            cloth++;
            if (recipe.Material is < FirstCloth or > LastCloth)
                return $"recipe {recipe.Key}: the material {recipe.Material} is no cloth {FirstCloth}..{LastCloth}";
            if (!OneSexAndPart(recipe.Base, catalogPieces, catalog, out var basePiece))
                return $"recipe {recipe.Key}: the base {recipe.Base} is no head, torso, arms or legs piece of one sex";
            if (!OneSexAndPart(recipe.Product, catalogPieces, catalog, out var product))
                return $"recipe {recipe.Key}: the product {recipe.Product} is no head, torso, arms or legs piece of one sex";
            if (product.Part != basePiece.Part || product.Sex != basePiece.Sex)
                return $"recipe {recipe.Key}: the product {recipe.Product} is not of the base {recipe.Base}'s sex and part";
            if (product.Enhancement != basePiece.Enhancement)
                return $"recipe {recipe.Key}: the product {recipe.Product} is +{product.Enhancement}, the base {recipe.Base} +{basePiece.Enhancement}";
            if (product.SetColour == 0)
                return $"recipe {recipe.Key}: the product {recipe.Product} has no set colour (catalog byte 40)";
            if (basePiece.SetColour != 0)
                return $"recipe {recipe.Key}: the base {recipe.Base} has a set colour (catalog byte 40)";
            var visual = (product.Part, product.Sex, product.Visual);
            if (visuals.TryGetValue(visual, out var other) && other != recipe.Material)
                return $"recipe {recipe.Key}: the product visual {product.Visual} of part {product.Part} and sex {product.Sex} is made by cloth " +
                    $"{other} and cloth {recipe.Material}";
            visuals[visual] = recipe.Material;
            kept[recipe.Base] = basePiece;
            kept[recipe.Product] = product;
        }
        recipes = read;
        pieces = kept;
        clothRecipes = cloth;
        return null;
    }

    /// <summary>A piece of one part (head, torso, arms or legs) that one sex wears and the other does not.</summary>
    private static bool OneSexAndPart(ushort id, Dictionary<ushort, Piece> pieces, ClientGearCatalog catalog, out Piece piece)
    {
        if (!pieces.TryGetValue(id, out piece) || piece.Part >= (byte)ClientGearCategory.Cape || piece.Sex > (byte)ClientGearSex.Female)
            return false;
        var part = (ClientGearCategory)piece.Part;
        return catalog.IsWearable(id, part, piece.Sex) && !catalog.IsWearable(id, part, (byte)(1 - piece.Sex));
    }

    /// <summary>LoadData/4003/0002.bin.</summary>
    private static Dictionary<ushort, Piece>? ReadGear(ReadOnlySpan<byte> gear, out string problem)
    {
        problem = "";
        if (gear.Length < GearHeaderLength)
        {
            problem = "the gear file is shorter than its header";
            return null;
        }
        var count = BinaryPrimitives.ReadUInt32LittleEndian(gear[8..]);
        if (count == 0 || gear.Length < GearHeaderLength + (long)count * GearRecordLength)
        {
            problem = $"the gear file holds {count} records in {gear.Length} bytes";
            return null;
        }
        var pieces = new Dictionary<ushort, Piece>((int)count);
        for (var index = 0; index < (int)count; index++)
        {
            var record = gear.Slice(GearHeaderLength + index * GearRecordLength, GearRecordLength);
            var enhancement = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            pieces[BinaryPrimitives.ReadUInt16LittleEndian(record[1..])] = new Piece(record[0], record[3],
                (byte)Math.Min(enhancement, byte.MaxValue), BinaryPrimitives.ReadUInt32LittleEndian(record[20..]), record[39], record[40], record[43]);
        }
        return pieces;
    }
}
