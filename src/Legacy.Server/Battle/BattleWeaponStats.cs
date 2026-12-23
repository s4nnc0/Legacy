using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// The base stats of a weapon, read from its row of LoadData/4002/00000002.bin (u32 count, then 30 bytes per catalog id).
/// </summary>
public static class BattleWeaponStats
{
    private const int RowLength = 30;
    private const int AttackOffset = 6;
    private const int AttackExtraOffset = 22;
    private const int DefenseOffset = 24;
    private const int DamageOffset = 7;
    private const int DamageExtraOffset = 23;
    private const int SiegeOffset = 28;

    private static byte[] _rows = [];

    public static bool Loaded => _rows.Length > 0;

    public static void Load(string clientRoot)
    {
        var path = Path.Combine(clientRoot, "LoadData", "4002", "00000002.bin");
        _rows = File.Exists(path) ? Rows(File.ReadAllBytes(path)) : [];
    }

    internal static void Load(ReadOnlySpan<byte> file) => _rows = Rows(file);

    internal static void Unload() => _rows = [];

    /// <summary>
    /// The rows, the last one padded with zeros: the client's file stops one byte short of count × 30 (16263 bytes for 542 rows).
    /// </summary>
    private static byte[] Rows(ReadOnlySpan<byte> file)
    {
        if (file.Length < 4)
            return [];
        var count = BinaryPrimitives.ReadInt32LittleEndian(file);
        if (count <= 0 || count > (file.Length - 4 + 1) / RowLength)
            return [];
        var rows = new byte[count * RowLength];
        file.Slice(4, Math.Min(rows.Length, file.Length - 4)).CopyTo(rows);
        return rows;
    }

    /// <summary>Bytes 8..12 of the weapon's row: what one temper level adds to Attack, Damage, Defense, Life and Musou.</summary>
    public static bool TryGetRises(ushort weapon, Span<byte> rises)
    {
        var row = weapon * RowLength;
        if (weapon == 0 || row + RowLength > _rows.Length || rises.Length < 5)
            return false;
        _rows.AsSpan(row + 8, 5).CopyTo(rises);
        return true;
    }

    /// <summary>The weapon's Damage and its siege multiplier in tenths: 10 + byte 28.</summary>
    public static bool TryGetSiege(ushort weapon, out int damage, out int multiplierTenths)
    {
        var row = weapon * RowLength;
        damage = multiplierTenths = 0;
        if (weapon == 0 || row + RowLength > _rows.Length)
            return false;
        damage = _rows[row + DamageOffset] + _rows[row + DamageExtraOffset];
        multiplierTenths = 10 + _rows[row + SiegeOffset];
        return damage > 0;
    }

    public static bool TryGet(ushort weapon, out int attack, out int defense)
    {
        var row = weapon * RowLength;
        attack = defense = 0;
        if (weapon == 0 || row + RowLength > _rows.Length)
            return false;
        attack = _rows[row + AttackOffset] + _rows[row + AttackExtraOffset];
        defense = _rows[row + DefenseOffset];
        return attack > 0 && defense > 0;
    }
}
