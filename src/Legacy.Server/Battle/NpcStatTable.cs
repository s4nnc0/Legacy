using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>The NPC stat rows a battle client holds, read from the same files.</summary>
public static class NpcStatTable
{
    public const int RowLength = 22;
    public const int RowCount = 0x94A;
    public const int HeadLength = 4;
    public const ushort NoWeapon = 0x1B1;
    public const ushort HighestWeapon = 0x21D;
    private const int CatalogRowLength = 30;
    private const int PrototypeRowLength = 15;

    private sealed record Table(short[] Attack, byte[] Defense, byte[] ActionSet, byte[] WeaponAttack, byte[] WeaponSet,
        Dictionary<ushort, (ushort Leader, ushort Member)> Models);

    private static Table? _table;
    private static string _missing = "not loaded";

    public static bool Loaded => _table is not null;

    /// <summary>What the start line says about the table: its rows, or why it is missing.</summary>
    public static string Describe() => _table is { } table
        ? $"LoadData/0002/09000004.bin, {table.Attack.Length} rows, {table.Models.Count} prototypes"
        : $"LoadData/0002/09000004.bin {_missing}";

    /// <summary>The three files below <paramref name="clientRoot"/>; a missing or short file leaves the table unloaded.</summary>
    public static void Load(string clientRoot)
    {
        var stats = Path.Combine(clientRoot, "LoadData", "0002", "09000004.bin");
        var catalog = Path.Combine(clientRoot, "LoadData", "4002", "00000002.bin");
        var prototypes = Path.Combine(clientRoot, "LoadData", "0002", "00000004.bin");
        var absent = new[] { stats, catalog, prototypes }.FirstOrDefault(path => !File.Exists(path));
        if (absent is not null)
        {
            (_table, _missing) = (null, $"missing ({Path.GetFileName(absent)} not found under the client root)");
            return;
        }
        try
        {
            Load(File.ReadAllBytes(stats), File.ReadAllBytes(catalog), File.ReadAllBytes(prototypes));
        }
        catch (InvalidDataException problem)
        {
            (_table, _missing) = (null, $"unusable ({problem.Message})");
        }
    }

    internal static void Load(ReadOnlySpan<byte> stats, ReadOnlySpan<byte> catalog, ReadOnlySpan<byte> prototypes)
    {
        if (stats.Length < HeadLength + RowCount * RowLength)
            throw new InvalidDataException($"the stat table holds {Math.Max(0, stats.Length - HeadLength) / RowLength} rows, the client decodes {RowCount}");
        if (catalog.Length < 4)
            throw new InvalidDataException("the weapon catalog has no head");
        if (prototypes.Length < 2)
            throw new InvalidDataException("the prototype table has no head");
        // The catalog file stops one byte short of count × 30; the last row's missing byte reads as 0.
        var weapons = Math.Min(BinaryPrimitives.ReadInt32LittleEndian(catalog), (catalog.Length - 4 + 1) / CatalogRowLength);
        var weaponAttack = new byte[Math.Max(0, weapons)];
        var weaponSet = new byte[weaponAttack.Length];
        for (var weapon = 0; weapon < weaponAttack.Length; weapon++)
        {
            var row = 4 + weapon * CatalogRowLength;
            weaponAttack[weapon] = row + 6 < catalog.Length ? catalog[row + 6] : (byte)0;
            weaponSet[weapon] = row + 18 < catalog.Length ? catalog[row + 18] : (byte)0;
        }
        var attack = new short[RowCount];
        var defense = new byte[RowCount];
        var actionSet = new byte[RowCount];
        for (var index = 0; index < RowCount; index++)
        {
            var row = stats.Slice(HeadLength + index * RowLength, RowLength);
            var weapon = BinaryPrimitives.ReadUInt16LittleEndian(row[20..]);
            if (weapon == 0)
                weapon = NoWeapon;
            attack[index] = (short)(row[9] + (weapon <= HighestWeapon && weapon < weaponAttack.Length ? weaponAttack[weapon] : 0));
            defense[index] = row[11];
            actionSet[index] = row[6];
        }
        var count = BinaryPrimitives.ReadUInt16LittleEndian(prototypes);
        if (prototypes.Length < 2 + count * PrototypeRowLength)
            throw new InvalidDataException($"the prototype table holds fewer than its {count} rows");
        var models = new Dictionary<ushort, (ushort, ushort)>(count);
        for (var index = 0; index < count; index++)
        {
            var row = prototypes.Slice(2 + index * PrototypeRowLength, PrototypeRowLength);
            models[BinaryPrimitives.ReadUInt16LittleEndian(row)] =
                (BinaryPrimitives.ReadUInt16LittleEndian(row[4..]), BinaryPrimitives.ReadUInt16LittleEndian(row[6..]));
        }
        _table = new Table(attack, defense, actionSet, weaponAttack, weaponSet, models);
        _missing = "";
    }

    internal static void Unload() => (_table, _missing) = (null, "not loaded");

    /// <summary>The leader model selectors of a Force's troops, captains, base guards and named officers.</summary>
    public static bool IsForceModel(int model) => model is >= 0xB8 and <= 0xFD;

    /// <summary>The stat row of a Force model, −1 for any other model.</summary>
    public static int RowOf(int model, int force) => IsForceModel(model) ? 70 * force + model - 0x40 : -1;

    /// <summary>A row's Attack (byte 9 + its weapon's byte 6), Defense (byte 11) and ACTT set (byte 6); false outside 0..0x949.</summary>
    public static bool TryGetRow(int row, out int attack, out int defense, out int actionSet)
    {
        (attack, defense, actionSet) = (0, 0, 0);
        if (_table is not { } table || row < 0 || row >= RowCount)
            return false;
        (attack, defense, actionSet) = (table.Attack[row], table.Defense[row], table.ActionSet[row]);
        return true;
    }

    /// <summary>A prototype's leader and member models in LoadData/0002/00000004.bin.</summary>
    public static bool TryGetModels(ushort prototype, out ushort leader, out ushort member)
    {
        (leader, member) = (0, 0);
        if (_table is not { } table || !table.Models.TryGetValue(prototype, out var models))
            return false;
        (leader, member) = models;
        return true;
    }

    /// <summary>A weapon's catalog byte 6 and its ACTT set (byte 18).</summary>
    public static bool TryGetWeapon(ushort weapon, out int attack, out int actionSet)
    {
        (attack, actionSet) = (0, 0);
        if (_table is not { } table || weapon >= table.WeaponAttack.Length)
            return false;
        (attack, actionSet) = (weapon <= HighestWeapon ? table.WeaponAttack[weapon] : 0, table.WeaponSet[weapon]);
        return true;
    }
}
