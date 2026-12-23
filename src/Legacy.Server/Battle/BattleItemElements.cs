using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// The element a special item gives its carrier's hits, as the client finds it: the item itself when it is an orb, else its first
/// component, else its second.
/// </summary>
public static class BattleItemElements
{
    public const ushort HighestItem = 0x3A8;

    private static (ushort First, ushort Second)[]? _components;

    public static bool Loaded => _components is not null;

    public static void Load(string clientRoot) =>
        Load(File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "0002", "00000005.bin")));

    internal static void Load(ReadOnlySpan<byte> items)
    {
        if (items.Length < 4)
            throw new InvalidDataException("Item components must start with a count.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(items);
        if (count > 0x10000 || items.Length < 4 + count * 6)
            throw new InvalidDataException("Item components are shorter than their count.");
        var components = new (ushort, ushort)[HighestItem + 1];
        for (var index = 0; index < count; index++)
        {
            var entry = items.Slice(4 + index * 6, 6);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            if (id <= HighestItem)
                components[id] = (BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]), BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]));
        }
        _components = components;
    }

    internal static void Unload() => _components = null;

    /// <summary>The element (0 none) and its level of an orb id.</summary>
    private static (int Element, int Level) Orb(ushort id) =>
        id is >= 6 and <= 15 ? ((id - 6) / 2 + 1, (id - 6) % 2 + 1) : (0, 0);

    /// <summary>The element and level a carried special item gives; (0, 0) for none.</summary>
    public static (int Element, int Level) Of(ushort item)
    {
        if (item == 0 || item > HighestItem)
            return (0, 0);
        if (Orb(item) is { Element: > 0 } own)
            return own;
        if (_components is not { } components)
            return (0, 0);
        var (first, second) = components[item];
        return Orb(first) is { Element: > 0 } byFirst ? byFirst : Orb(second);
    }

    public static bool Has(ushort item, ushort x)
    {
        if (item == 0 || x == 0)
            return false;
        if (item == x)
            return true;
        if (item > HighestItem || _components is not { } components)
            return false;
        var (first, second) = components[item];
        return first == x || second == x;
    }

    /// <summary>A Spirit or Soul item stops the Phoenix Advanced Upgrade's element.</summary>
    public static bool IsSpiritOrSoul(ushort item) => item is >= 77 and <= 172 or >= 474 and <= 569;
}
