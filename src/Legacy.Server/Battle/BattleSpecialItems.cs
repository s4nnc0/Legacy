using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// What a participant's special item adds to its own stats, as the client computes them itself from the bootstrap's item.
/// </summary>
public static class BattleSpecialItems
{
    public const int AttackKind = 1, DamageKind = 2, DefenseKind = 3, LifeKind = 4, MusouKind = 5;

    private static readonly ushort[] PairItems = [64, 65, 289, 290, 66];

    /// <summary>Entries 50..59 of LoadData/0002/00000007.bin (the values read there when it is not loaded).</summary>
    private static (int Kind, int Value)[] _pairs = [(2, 25), (3, 15), (4, 30), (1, 15), (5, 30)];

    public static void Load(string clientRoot)
    {
        var data = File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "0002", "00000007.bin"));
        if (data.Length < 4 + 60 * 4 || BinaryPrimitives.ReadUInt32LittleEndian(data) < 60)
            throw new InvalidDataException("LoadData/0002/00000007.bin must hold at least 60 entries.");
        _pairs = Enumerable.Range(0, PairItems.Length).Select(index =>
            ((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4 + (50 + 2 * index) * 4)),
             (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4 + (51 + 2 * index) * 4)))).ToArray();
    }

    public static bool IsSoul(ushort item) => item is >= 125 and <= 172 or >= 522 and <= 569;

    public static int PairBonus(ushort item, int kind)
    {
        var bonus = 0;
        for (var index = 0; index < PairItems.Length; index++)
            if (_pairs[index].Kind == kind && BattleItemElements.Has(item, PairItems[index]))
                bonus = _pairs[index].Value;
        return bonus;
    }

    private static int Pick(ushort item, ushort low, int lowValue, ushort high, int highValue) =>
        BattleItemElements.Has(item, low) ? lowValue : BattleItemElements.Has(item, high) ? highValue : 0;

    public static int Life(ushort item) => item == 0 ? 0 : Pick(item, 22, 30, 23, 50) + PairBonus(item, LifeKind) + (IsSoul(item) ? 10 : 0);

    public static int Musou(ushort item) => item == 0 ? 0 : Pick(item, 24, 30, 25, 50) + PairBonus(item, MusouKind) + (IsSoul(item) ? 10 : 0);

    public static int Defense(ushort item) => item == 0 ? 0 : Pick(item, 26, 15, 27, 25) + PairBonus(item, DefenseKind) + (IsSoul(item) ? 10 : 0);

    /// <summary>The Time Scroll 60: 0x12C ticks, else the Eternity Scroll 61: 0x258.</summary>
    public static int TimerBonusTicks(ushort item) => item == 0 ? 0 : Pick(item, 60, 0x12C, 61, 0x258);

    public static int Attack(ushort item) => item == 0 ? 0 : Pick(item, 20, 15, 21, 25) + PairBonus(item, AttackKind) + (IsSoul(item) ? 10 : 0);

    /// <summary>The Damage the special item adds, a server rule.</summary>
    public static int Damage(ushort item) => item == 0 ? 0 : Pick(item, 32, 25, 33, 40) + PairBonus(item, DamageKind);
}
