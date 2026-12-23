using System.Buffers.Binary;
using System.Text;

namespace Legacy.Server.Battle;

/// <summary>A lieutenant chosen in Battle Preparations and frozen at the launch: its list index and its 79-byte block.</summary>
public sealed record LieutenantEntry(byte Index, string Name, byte Type, ushort Weapon)
{
    public const byte Life = 0x8C;
    public const byte Musou = 0x8C;

    /// <summary>The level (block 49), the client's Life and Musou maxima.</summary>
    public byte Level { get; init; } = 1;

    public byte MaxLife { get; init; } = Life;

    public byte MaxMusou { get; init; } = Musou;

    /// <summary>The three skill bytes.</summary>
    public byte FirstSkill { get; init; }

    public byte SecondSkill { get; init; }

    public byte ThirdSkill { get; init; }

    public byte[] Block() => LieutenantBlock.Build(Name, Type, Weapon, Level, MaxLife, MaxMusou, FirstSkill, SecondSkill, ThirdSkill);
}

/// <summary>
/// The lieutenant block the client reads in the Battle Preparations list and, with record flag 8, in the bootstrap record at wire 314..392.
/// </summary>
public static partial class LieutenantBlock
{
    public const int Length = 79;
    public const int RecordOffset = 314;
    public const int RecordControlOffset = 45;
    public const byte FlagLieutenant = 8;
    public const int NameLength = 30;

    /// <summary>The three skill bytes: block 57..59.</summary>
    public const int SkillOffset = 57;

    /// <summary>The highest weapon id a lieutenant may carry.</summary>
    public const ushort HighestWeapon = 0x21D;

    public static byte[] Build(string name, byte type, ushort weapon, byte level = 1, byte life = LieutenantEntry.Life,
        byte musou = LieutenantEntry.Musou, byte firstSkill = 0, byte secondSkill = 0, byte thirdSkill = 0)
    {
        ArgumentNullException.ThrowIfNull(name);
        var ascii = Encoding.ASCII.GetBytes(name);
        if (ascii.Length > NameLength || ascii.Any(value => value is < 0x20 or > 0x7E) || weapon is 0 or > HighestWeapon)
            throw new ArgumentOutOfRangeException(nameof(name));
        var block = new byte[Length];
        ascii.CopyTo(block, 0);
        block[31] = type;
        (block[34], block[35]) = (0x24, 0x5F);
        (block[37], block[38]) = (0x00, 0x01);
        (block[39], block[40]) = (0x00, 0x06);
        (block[41], block[42]) = (0x34, 0xB5);
        block[43] = 0x58;
        BinaryPrimitives.WriteUInt16BigEndian(block.AsSpan(46), weapon);
        block[49] = level;
        block[51] = life == 0 ? LieutenantEntry.Life : life;
        block[52] = musou == 0 ? LieutenantEntry.Musou : musou;
        (block[53], block[54], block[55]) = (0x3C, 0x28, 0x6E);
        if (firstSkill > LieutenantSkills.HighestValue || secondSkill > LieutenantSkills.HighestValue || thirdSkill > LieutenantSkills.HighestValue)
            throw new ArgumentOutOfRangeException(nameof(firstSkill));
        (block[SkillOffset], block[SkillOffset + 1], block[SkillOffset + 2]) = (firstSkill, secondSkill, thirdSkill);
        return block;
    }

    /// <summary>A record with a lieutenant: flag 8, wire 45 zero, the block at wire 314.</summary>
    public static void WriteTo(Span<byte> record, LieutenantEntry? entry)
    {
        if (entry is null)
            return;
        record[ArenaBattleCodec.RecordFlagsOffset] |= FlagLieutenant;
        record[RecordControlOffset] = 0;
        entry.Block().CopyTo(record[RecordOffset..(RecordOffset + Length)]);
    }
}
