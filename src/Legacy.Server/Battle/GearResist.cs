namespace Legacy.Server.Battle;

/// <summary>
/// The element resistance of the five worn pieces as the bootstrap carries it: record wire 57 + 3i / 58 + 3i / 59 + 3i = piece i's element
/// type, level and bonus bars.
/// </summary>
public sealed class GearResist
{
    public const int Pieces = 5;
    public const int WireLength = Pieces * 3;

    /// <summary>A piece's element level: at most 5.</summary>
    public const int MaxLevel = 5;

    private readonly byte[] _types = new byte[Pieces];
    private readonly byte[] _levels = new byte[Pieces];
    private readonly byte[] _bars = new byte[Pieces];

    public static GearResist None { get; } = new();

    public bool IsEmpty => Array.TrueForAll(_levels, level => level == 0);

    /// <summary>The built-in element of each worn piece (catalog bytes 43 / 44), no bars; the cape slot stays empty.</summary>
    public static GearResist Of(ReadOnlySpan<ushort> worn)
    {
        var resist = new GearResist();
        for (var piece = 0; piece < Pieces - 1 && piece < worn.Length; piece++)
        {
            var (type, stars) = GearStats.ElementOf(worn[piece]);
            if (type is < 1 or > 5 || stars <= 0)
                continue;
            resist._types[piece] = (byte)type;
            resist._levels[piece] = (byte)Math.Min(stars, MaxLevel);
        }
        return resist;
    }

    /// <summary>How many pieces resist <paramref name="element"/> with a level of at least 1.</summary>
    public int PiecesOf(int element)
    {
        var count = 0;
        for (var piece = 0; piece < Pieces; piece++)
            if (_types[piece] == element && _levels[piece] > 0)
                count++;
        return count;
    }

    public void WriteWire(Span<byte> wire)
    {
        if (wire.Length < WireLength)
            throw new ArgumentException("The resistance wire holds three bytes for each of five pieces.", nameof(wire));
        for (var piece = 0; piece < Pieces; piece++)
        {
            wire[piece * 3] = _types[piece];
            wire[piece * 3 + 1] = _levels[piece];
            wire[piece * 3 + 2] = _bars[piece];
        }
    }

    /// <summary>The resistance <see cref="WriteWire"/> wrote: the three bytes of each of the five pieces in turn.</summary>
    public static GearResist FromWire(ReadOnlySpan<byte> wire)
    {
        if (wire.Length != WireLength)
            throw new ArgumentException("The resistance wire holds three bytes for each of five pieces.", nameof(wire));
        if (!wire.ContainsAnyExcept((byte)0))
            return None;
        var resist = new GearResist();
        for (var piece = 0; piece < Pieces; piece++)
        {
            resist._types[piece] = wire[piece * 3];
            resist._levels[piece] = wire[piece * 3 + 1];
            resist._bars[piece] = wire[piece * 3 + 2];
        }
        return resist;
    }

    public override string ToString() =>
        IsEmpty ? "none" : string.Join(" ", Enumerable.Range(0, Pieces).Where(piece => _levels[piece] > 0)
            .Select(piece => $"slot{piece}:e{_types[piece]}L{_levels[piece]}"));
}
