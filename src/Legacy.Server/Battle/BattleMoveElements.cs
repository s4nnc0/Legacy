using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// The element fields of every move, read from the client's ACTT (LoadData/0006/ct000000.bin, the table <see cref="BattleMusouPower"/>
/// reads).
/// </summary>
public static class BattleMoveElements
{
    public const int FlagsOffset = 0x04;
    public const int ElementOffset = 0x19;
    public const uint TrueMusouFlag = 0x8;
    public const uint CarrierFlag = 0x20000;

    public const int Fire = 1;
    public const int Vorpal = 3;

    private const byte OtherElement = 6;
    private const byte NoElement = 7;
    private const byte TrueMusouBit = 0x08;
    private const byte CarrierBit = 0x10;

    private static byte[][]? _motions;
    private static byte[]? _attacks;

    public static bool Loaded => _motions is not null;

    public static void Load(string clientRoot) =>
        Load(File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "0006", "ct000000.bin")));

    internal static void Load(ReadOnlySpan<byte> actions)
    {
        if (actions.Length < BattleMusouCatalog.ActionDataOffset || !actions[..8].SequenceEqual("ACTT0001"u8))
            throw new InvalidDataException("Move element table must be ACTT0001.");
        var motions = new byte[BattleMusouCatalog.ActionSets][];
        for (var set = 0; set < BattleMusouCatalog.ActionSets; set++)
        {
            var relative = BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice(8 + set * 20 + 8));
            var offset = (long)BattleMusouCatalog.ActionDataOffset + relative;
            if (offset > actions.Length - 106 * 32)
                throw new InvalidDataException($"Move element set {set} is out of bounds.");
            var rows = new byte[256];
            for (var motion = 150; motion < 256; motion++)
                rows[motion] = Pack(actions.Slice((int)offset + (motion - 150) * 32, 32));
            motions[set] = rows;
        }
        byte[]? attacks = null;
        if (actions.Length >= BattleMusouPower.AttackTableOffset + BattleMusouPower.AttackRecords * BattleMusouPower.AttackRecordLength)
        {
            attacks = new byte[BattleMusouPower.AttackRecords];
            for (var id = 0; id < BattleMusouPower.AttackRecords; id++)
                attacks[id] = Pack(actions.Slice(BattleMusouPower.AttackTableOffset + id * BattleMusouPower.AttackRecordLength,
                    BattleMusouPower.AttackRecordLength));
        }
        _motions = motions;
        _attacks = attacks;
    }

    internal static void Unload() => (_motions, _attacks) = (null, null);

    private static byte Pack(ReadOnlySpan<byte> row)
    {
        var element = row[ElementOffset];
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(row[FlagsOffset..]);
        // Another value is still the move's own element for the client (not a carrier); 6 stands for it here.
        var packed = element is 0xFF or 6 ? NoElement : element > 5 ? OtherElement : element;
        if ((flags & TrueMusouFlag) != 0) packed |= TrueMusouBit;
        if ((flags & CarrierFlag) != 0) packed |= CarrierBit;
        return packed;
    }

    /// <summary>The element fields of a reported hit's move in an action set.</summary>
    public readonly record struct Move(bool Known, int Natural, bool TrueMusou, bool Carrier);

    /// <summary>The move of a reported hit: its attack record, or its motion row (a motion below 150 has none).</summary>
    public static Move Of(int set, ClientHitDetail hit)
    {
        if (_motions is not { } motions || set < 0 || set >= motions.Length)
            return default;
        byte packed;
        if (hit.AttackId < ClientHitDetail.NoAttack)
        {
            if (_attacks is not { } attacks)
                return default;
            packed = attacks[hit.AttackId];
        }
        else if (hit.Motion >= 150)
            packed = motions[set][hit.Motion];
        else
            return default;
        var natural = packed & 0x07;
        return new Move(true, natural == NoElement ? -1 : natural, (packed & TrueMusouBit) != 0, (packed & CarrierBit) != 0);
    }
}
