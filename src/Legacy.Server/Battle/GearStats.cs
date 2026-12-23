using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>The seven stats of worn gear in the bootstrap's wire order (participant record wire 24..36, s16 each).</summary>
public readonly record struct GearStatLine(int Attack, int Damage, int Defense, int Life, int Musou, int Speed, int Jump)
{
    public static GearStatLine Zero => default;

    public bool IsZero => this == default;

    public static GearStatLine operator +(GearStatLine a, GearStatLine b) => new(a.Attack + b.Attack, a.Damage + b.Damage,
        a.Defense + b.Defense, a.Life + b.Life, a.Musou + b.Musou, a.Speed + b.Speed, a.Jump + b.Jump);

    public override string ToString() => $"A{Attack}/Dm{Damage}/D{Defense}/L{Life}/M{Musou}/S{Speed}/J{Jump}";
}

/// <summary>The stats of every gear piece, read once from LoadData/4003/0002.bin.</summary>
public static class GearStats
{
    private const int HeaderLength = 12;
    private const int RecordLength = 45;
    private const int StatsOffset = 32;
    private const int ElementOffset = 43;
    private const int Stride = 10; // Musou, Life, Defense, Attack, Damage, Speed, Jump, element type, stars, Status
    private const int StatusOffset = 42;

    private static sbyte[] _rows = [];

    public static bool Loaded => _rows.Length > 0;

    public static int Records { get; private set; }

    public static int WithElement { get; private set; }

    public static void Load(string clientRoot)
    {
        var path = Path.Combine(clientRoot, "LoadData", "4003", "0002.bin");
        if (File.Exists(path))
            Load(File.ReadAllBytes(path));
    }

    internal static void Load(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderLength)
            throw new InvalidDataException("The gear table is shorter than its header.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[8..]);
        if (count <= 0 || file.Length < HeaderLength + (long)count * RecordLength)
            throw new InvalidDataException($"The gear table holds {count} records in {file.Length} bytes.");
        var highest = 0;
        for (var index = 0; index < count; index++)
            highest = Math.Max(highest, BinaryPrimitives.ReadUInt16LittleEndian(file[(HeaderLength + index * RecordLength + 1)..]));
        var rows = new sbyte[(highest + 1) * Stride];
        var withElement = 0;
        for (var index = 0; index < count; index++)
        {
            var record = file.Slice(HeaderLength + index * RecordLength, RecordLength);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(record[1..]);
            for (var stat = 0; stat < 7; stat++)
                rows[id * Stride + stat] = (sbyte)record[StatsOffset + stat];
            rows[id * Stride + 7] = (sbyte)record[ElementOffset];
            rows[id * Stride + 8] = (sbyte)record[ElementOffset + 1];
            rows[id * Stride + 9] = (sbyte)record[StatusOffset];
            if (record[ElementOffset] != 0 || record[ElementOffset + 1] != 0)
                withElement++;
        }
        _rows = rows;
        Records = count;
        WithElement = withElement;
    }

    internal static void Unload() => _rows = [];

    /// <summary>A piece's stats in wire order; zero for id 0, an unknown id or an unloaded table.</summary>
    public static GearStatLine Of(ushort id)
    {
        var at = id * Stride;
        if (id == 0 || at + Stride > _rows.Length)
            return GearStatLine.Zero;
        var row = _rows.AsSpan(at, Stride);
        // File order Musou, Life, Defense, Attack, Damage, Speed, Jump; wire order Attack, Damage, Defense, Life, Musou, Speed, Jump.
        return new GearStatLine(row[3], row[4], row[2], row[1], row[0], row[5], row[6]);
    }

    /// <summary>A piece's built-in element: its type and stars (0, 0 for none).</summary>
    public static (int Type, int Stars) ElementOf(ushort id)
    {
        var at = id * Stride;
        return id == 0 || at + Stride > _rows.Length ? (0, 0) : (_rows[at + 7], _rows[at + 8]);
    }

    public const int WireLength = 14;

    /// <summary>
    /// Record wire 24..36 as the decoder reads them: Attack, Damage, Defense, Life, Musou, Speed, Jump, each as a signed 16-bit value.
    /// </summary>
    public static void WriteWire(Span<byte> wire, GearStatLine gear)
    {
        if (wire.Length < WireLength)
            throw new ArgumentException("The gear wire holds seven 16-bit values.", nameof(wire));
        ReadOnlySpan<int> values = [gear.Attack, gear.Damage, gear.Defense, gear.Life, gear.Musou, gear.Speed, gear.Jump];
        for (var index = 0; index < values.Length; index++)
            BinaryPrimitives.WriteInt16BigEndian(wire[(index * 2)..], (short)Math.Clamp(values[index], short.MinValue, short.MaxValue));
    }

    /// <summary>The Status a piece asks of its wearer in the House Wardrobe (catalog byte 42).</summary>
    public static int StatusNeeded(ushort id)
    {
        var at = id * Stride;
        return id == 0 || at + Stride > _rows.Length ? 0 : (byte)_rows[at + 9];
    }

    /// <summary>The highest catalog id in the table (the dense array's last row).</summary>
    public static int HighestId => _rows.Length / Stride - 1;

    /// <summary>The sum over the worn pieces (head, torso, arms, legs, cape).</summary>
    public static GearStatLine Sum(ReadOnlySpan<ushort> worn)
    {
        var sum = GearStatLine.Zero;
        foreach (var id in worn)
            sum += Of(id);
        return sum;
    }
}
