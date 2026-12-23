using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class BlacksmithCost
{
    /// <summary>A u16 at list offset 25 under Free.</summary>
    public const ushort FreeDivisorA = 0;

    /// <summary>B u32 at list offset 27 under Free: 300 + 100 000 is above 900 000 / 10, so every price floors to 0.</summary>
    public const uint FreeDivisorB = 100_000;

    /// <summary>The least gem held byte under Free: the gems of the last level, 4 → 5.</summary>
    public const byte FreeGemsHeld = WeaponInstance.MaximumTemperLevelPerStat;

    public const int DivisorAOffset = 25;
    public const int DivisorBOffset = 27;

    /// <summary>The list without its records: 38 bytes up to the records, the 0x48 end marker and the 24-byte gem block.</summary>
    public const int EmptyListLength = 63;

    /// <summary>5 gems and 3 jewels of {u16 id, u8 held} at the end of the list.</summary>
    public const int GemBlockLength = 24;

    private static BlacksmithCostTestingRule _rule = BlacksmithCostTestingRule.Retail;

    public static BlacksmithCostTestingRule Rule => _rule;

    public static bool Free => _rule == BlacksmithCostTestingRule.Free;

    /// <summary>What a Temper takes under Free: no gold, no Legacy Points, no items.</summary>
    public static WeaponServiceCharge NoCharge { get; } = new(0, 0, []);

    /// <summary>The rule of every Temper list and action afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void Use(BlacksmithCostTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.blacksmithCost must be retail or free.");
        _rule = rule;
    }

    /// <summary>
    /// Writes the Free divisor and the gem floor into a Temper or Max Temper list built by
    /// <see cref="BlacksmithWireCodec.BuildTemperList"/> and returns the same array.
    /// </summary>
    public static byte[] PatchTemperList(byte[] list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var records = list.Length - EmptyListLength;
        if (records < 0 || records % ArmoryWireCodec.RecordLength != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(list) != (ushort)GameOpcode.SceneTaskData ||
            BinaryPrimitives.ReadInt32BigEndian(list.AsSpan(17)) != records / ArmoryWireCodec.RecordLength ||
            list[list.Length - GemBlockLength - 1] != ArmoryWireCodec.EndMarker)
            throw new ArgumentException("Not a Temper list of 63 + 44·N bytes.", nameof(list));
        var gems = list.Length - GemBlockLength;
        for (var index = 0; index < BlacksmithWireCodec.Gems.Length; index++)
            if (BinaryPrimitives.ReadUInt16BigEndian(list.AsSpan(gems + 3 * index)) != BlacksmithWireCodec.Gems[index])
                throw new ArgumentException($"The Temper list's gem entry {index} is not gem {BlacksmithWireCodec.Gems[index]}.", nameof(list));
        BinaryPrimitives.WriteUInt16BigEndian(list.AsSpan(DivisorAOffset), FreeDivisorA);
        BinaryPrimitives.WriteUInt32BigEndian(list.AsSpan(DivisorBOffset), FreeDivisorB);
        for (var index = 0; index < BlacksmithWireCodec.Gems.Length; index++)
        {
            var held = gems + 3 * index + 2;
            list[held] = Math.Max(list[held], FreeGemsHeld);
        }
        return list;
    }

    /// <summary>The start line of the rule; without the Blacksmith's Temper it has no effect.</summary>
    public static string StartLine(BlacksmithCostTestingRule rule, BlacksmithTestingRule blacksmith) =>
        $"Blacksmith cost: {rule} (" + (rule == BlacksmithCostTestingRule.Free
            ? $"the Temper and Max Temper lists carry the price divisor B = {FreeDivisorB}, so the client prices every row 0 Gold, " +
              $"and each gem's held count at least {FreeGemsHeld}; a Temper takes no gold and no gems; the chat line after it " +
              "still names L+1 gems, which the client computes itself"
            : "the client's price with A = B = 0 and L+1 gems of the stat, both taken") +
        (blacksmith.HasFlag(BlacksmithTestingRule.Temper) ? "" : "; no effect: testing.blacksmith has no temper") + ").";

    /// <summary>The line after a Temper under Free: what was taken, beside the retail price the line before it names.</summary>
    public static string FreeLine(long connection, long retailPrice, int retailGems, ushort stat) =>
        $"Game[{connection}] Blacksmith cost free: 0 gold, 0 gems taken (the retail price is {retailPrice} gold and {retailGems} gem {stat}).";
}
