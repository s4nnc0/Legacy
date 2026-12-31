using System.Buffers.Binary;

namespace Legacy.Server.Game;

public static class LoomRules
{
    /// <summary>Ore, item 174 (the Forge's).</summary>
    public const ushort Ore = ForgeRules.Ore;

    /// <summary>House furniture templates of the looms.</summary>
    public const ushort LoomTemplate = 60, HandLoomTemplate = 61, HeavyLoomTemplate = 75, MastersLoomTemplate = 226;

    /// <summary>The Masters Loom's tier: the client's text 26:1168 "…to +8.", or 10 under testing.loomFurniture mastersAll.</summary>
    public const byte MastersTier = 8;

    /// <summary>The tier no +level of the loaded table exceeds: 10, or 11 with the expanded table's +11 pieces.</summary>
    public static byte MastersAllTier => (byte)Math.Max(MaximumEnhancement, (int)_highest);

    public const byte MaximumElementLevel = 5;

    /// <summary>The highest gear +level of the client's catalog (bytes 8..11 of every record of LoadData/4003/0002.bin).</summary>
    public const int MaximumEnhancement = 10;

    private const int HeaderLength = 12;
    private const int RecordLength = 45;

    private static byte[] _enhancements = [];
    private static byte _highest;
    private static ClientGearCatalog? _catalog;

    public static IReadOnlyList<ushort> Scrolls { get; } = [64, 65, 66, 289, 290];

    /// <summary>The element of a scroll: 64 Fire 1, 65 Ice 2, 66 Lightning 5, 289 Vorpal 3, 290 Wind 4; 0 for any other item.</summary>
    public static byte ElementOfScroll(ushort item) => item switch
    {
        64 => 1,
        65 => 2,
        66 => 5,
        289 => 3,
        290 => 4,
        _ => 0,
    };

    public static bool TryAddGearElement(byte type, byte level, ushort scroll, out byte newType, out byte newLevel)
    {
        newType = ElementOfScroll(scroll);
        newLevel = 0;
        if (newType == 0)
            return false;
        if (level > 0 && type == newType)
        {
            if (level >= MaximumElementLevel)
                return false;
            newLevel = checked((byte)(level + 1));
            return true;
        }
        newLevel = 1;
        return true;
    }

    /// <summary>True when the scroll replaces another element of the piece.</summary>
    public static bool Replaces(byte type, byte level, ushort scroll) =>
        level > 0 && type != 0 && ElementOfScroll(scroll) is var scrolled && scrolled != 0 && scrolled != type;

    /// <summary>The Ore of an attempt: max(1, ⌊(new level + 1) / 2⌋) = 1, 1, 2, 2, 3.</summary>
    public static int OreForElement(int newLevel) => Math.Max(1, (newLevel + 1) >> 1);

    public static int SkillTerm(int skill) => skill switch
    {
        <= 10 => 3 * skill + 5,
        <= 25 => skill + 25,
        <= 50 => 35 + 6 * skill / 10,
        _ => 40 + skill / 2,
    };

    public static int ElementRate(int skill, int technology, int newLevel, int enhancement, int tier, bool communal)
    {
        var rate = (6 - newLevel) * SkillTerm(skill) / 3 + technology / 2 - 4 * enhancement;
        rate = Math.Clamp(rate, 5, 90);
        if (enhancement > tier)
            rate = Math.Clamp(rate / 2 + 4 * (5 - newLevel - enhancement), 0, 4);
        if (communal)
            rate = 2 * rate / 3;
        return rate;
    }

    /// <summary>The rate the confirm shows: 7:967 "X%" with no offset, else min(90, rate + offset).</summary>
    public static int ShownPercent(int rate, int offset) => offset == 0 ? rate : Math.Min(90, rate + offset);

    public static bool IsLoom(int template) =>
        template is LoomTemplate or HandLoomTemplate or HeavyLoomTemplate or MastersLoomTemplate;

    /// <summary>The tier g of a loom (the highest gear +level at the full rate).</summary>
    public static byte TierOf(int template, byte mastersTier) => template switch
    {
        LoomTemplate => 3,
        HandLoomTemplate => 5,
        HeavyLoomTemplate => 7,
        MastersLoomTemplate => mastersTier,
        _ => 0,
    };

    /// <summary>True once the client's gear file is loaded (<see cref="Load(string)"/>).</summary>
    public static bool Loaded => _enhancements.Length > 0 && _catalog is not null;

    /// <summary>The gear records loaded.</summary>
    public static int Pieces { get; private set; }

    /// <summary>The client's gear catalog the Loom lists from when the testing closet is off (the Wardrobe's own +0 rows).</summary>
    public static ClientGearCatalog Catalog => _catalog ?? ClientGearCatalog.Empty;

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
        var file = File.ReadAllBytes(path);
        var catalog = ClientGearCatalog.Load(clientRoot);
        LoadTable(file, catalog.HasZGear);
        _catalog = catalog;
    }

    internal static void LoadTable(ReadOnlySpan<byte> file, bool extendedCatalog = false)
    {
        if (file.Length < HeaderLength)
            throw new InvalidDataException("The gear table is shorter than its header.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[8..]);
        if (count <= 0 || file.Length < HeaderLength + (long)count * RecordLength)
            throw new InvalidDataException($"The gear table holds {count} records in {file.Length} bytes.");
        var highest = 0;
        for (var index = 0; index < count; index++)
            highest = Math.Max(highest, BinaryPrimitives.ReadUInt16LittleEndian(file[(HeaderLength + index * RecordLength + 1)..]));
        var table = new byte[highest + 1];
        for (var index = 0; index < count; index++)
        {
            var record = file.Slice(HeaderLength + index * RecordLength, RecordLength);
            var enhancement = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            if (enhancement > (extendedCatalog ? 11u : MaximumEnhancement))
                throw new InvalidDataException($"Gear record {index} has the +level {enhancement}.");
            table[BinaryPrimitives.ReadUInt16LittleEndian(record[1..])] = (byte)enhancement;
        }
        _enhancements = table;
        _highest = table.Max();
        Pieces = count;
    }

    public static void Unload()
    {
        _enhancements = [];
        _catalog = null;
        Pieces = 0;
    }

    /// <summary>A piece's +level L (catalog bytes 8..11); 0 for an unknown id or an unloaded table.</summary>
    public static byte EnhancementOf(ushort id) => id < _enhancements.Length ? _enhancements[id] : (byte)0;
}
