using System.Buffers.Binary;

namespace Legacy.Server.Game;

public static class LoomDyeRules
{
    /// <summary>The House Loom's Dye row (registry label 287 "Dye").</summary>
    public const ushort DyeTask = 287;

    /// <summary>The dyes of table 6 (category 2): Powdered Dye, Liquid Dye, Concentrated Dye.</summary>
    public const ushort PowderedDye = 175, LiquidDye = 176, ConcentratedDye = 177;

    /// <summary>The highest colour a dye gives and the highest a torso visual's table holds (4 entries).</summary>
    public const byte MaximumColour = 3;

    private const int HeaderLength = 12;
    private const int RecordLength = 45;
    private const int FixedColourOffset = 40;
    private const byte CapeCategory = 4;

    private static byte[] _category = [];
    private static bool[] _fixedColour = [];

    /// <summary>The dyes in item order, as the list's 3 × {u16 dye, u8 held} block carries them.</summary>
    public static IReadOnlyList<ushort> Dyes { get; } = [PowderedDye, LiquidDye, ConcentratedDye];

    /// <summary>The colour a dye gives: 175 → 1, 176 → 2, 177 → 3, any other item 0.</summary>
    public static byte DyeColour(ushort item) => item switch
    {
        PowderedDye => 1,
        LiquidDye => 2,
        ConcentratedDye => 3,
        _ => 0,
    };

    public static string ColourName(byte colour) => colour switch
    {
        0 => "its own colour",
        1 => "the Powdered Dye colour",
        2 => "the Liquid Dye colour",
        3 => "the Concentrated Dye colour",
        _ => $"colour {colour}",
    };

    /// <summary>
    /// The Ore of a dye: the list row's +8 = max(1, catalog +8), which the confirm shows and the row is greyed above the Ore held.
    /// </summary>
    public static int OreForDye(int enhancement) => Math.Max(1, enhancement);

    public static int DyeRate(int skill, int technology, int enhancement, int tier, bool communal)
    {
        var rate = (LoomRules.SkillTerm(skill) >> 1) + (technology >> 2) - 4 * enhancement;
        rate = Math.Clamp(Math.Max(rate, technology / 20), 3, 90);
        if (enhancement > tier)
            rate = Math.Clamp(rate / 5, 1, 4);
        if (communal)
            rate = Math.Max(1, rate / 3);
        return rate;
    }

    public static byte UnexpectedColour(byte current, byte chosen, int roll)
    {
        Span<byte> candidates = stackalloc byte[MaximumColour];
        var count = 0;
        for (byte colour = 1; colour <= MaximumColour; colour++)
            if (colour != current && colour != chosen)
                candidates[count++] = colour;
        if (count == 0)
            throw new ArgumentOutOfRangeException(nameof(chosen), "A dye's colour is 1..3.");
        return candidates[(int)((uint)roll % (uint)count)];
    }

    /// <summary>True once the client's gear file is loaded (<see cref="Load(string)"/>).</summary>
    public static bool Loaded => _category.Length > 0;

    /// <summary>The gear records loaded, and those of a set colour (catalog byte 40 ≠ 0).</summary>
    public static int Pieces { get; private set; }

    public static int FixedColourPieces { get; private set; }

    /// <summary>Reads LoadData/4003/0002.bin below <paramref name="clientRoot"/>.</summary>
    public static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var path = Path.Combine(clientRoot, "LoadData", "4003", "0002.bin");
        if (!File.Exists(path))
        {
            Unload();
            return;
        }
        LoadTable(File.ReadAllBytes(path));
    }

    internal static void LoadTable(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderLength)
            throw new InvalidDataException("The gear table is shorter than its header.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[8..]);
        if (count <= 0 || file.Length < HeaderLength + (long)count * RecordLength)
            throw new InvalidDataException($"The gear table holds {count} records in {file.Length} bytes.");
        var highest = 0;
        for (var index = 0; index < count; index++)
            highest = Math.Max(highest, BinaryPrimitives.ReadUInt16LittleEndian(file[(HeaderLength + index * RecordLength + 1)..]));
        var category = new byte[highest + 1];
        category.AsSpan().Fill(byte.MaxValue);
        var fixedColour = new bool[highest + 1];
        var fixedPieces = 0;
        for (var index = 0; index < count; index++)
        {
            var record = file.Slice(HeaderLength + index * RecordLength, RecordLength);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(record[1..]);
            category[id] = record[0];
            fixedColour[id] = record[FixedColourOffset] != 0;
            if (fixedColour[id])
                fixedPieces++;
        }
        _category = category;
        _fixedColour = fixedColour;
        Pieces = count;
        FixedColourPieces = fixedPieces;
    }

    public static void Unload()
    {
        _category = [];
        _fixedColour = [];
        Pieces = 0;
        FixedColourPieces = 0;
    }

    /// <summary>
    /// True for a piece the Dye takes: a head, torso, arms or legs piece of the client's gear file whose catalog byte 40 is 0; a cape
    /// never.
    /// </summary>
    public static bool Dyeable(ushort id) =>
        id != 0 && id < _category.Length && _category[id] < CapeCategory && !_fixedColour[id];
}
