using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// The flask ring of a weapon (help table 18, 650: "Flask Upgrade: I"; table 8, 1105..1109: Attack, Damage, Defense, Life and Musou
/// Upgrade).
/// </summary>
public static class CampaignFlaskRing
{
    public const int Positions = 8;
    public const int MaximumFlasks = 7;

    /// <summary>Kind 20 (class 2): the flask, one ring slot.</summary>
    public const byte FlaskKind = 20;
    public const int LayoutCount = 108;
    public const int WeaponRecordLength = 30;

    private static readonly byte[] Layouts = Convert.FromHexString(
        "000a0d0c050e0b0f000d0c0e050b0a0f000e0b0c050d0a10000e0d0a050c0b10000b0a0d050c0e11000e0a0c050d0b11" +
        "000d0a0c050e0b12000b0e0a050c0d12000c0b0d050e0a13000e0a0b050c0d13000a0d0c050e0b14000d0b0e050c0a14" +
        "000b0c0d050e0a15000b0c0e050d0a15000a0e0d050c0b16000a0b0c050e0d16000e0b0d050a0c17000b0a0e050d0c17" +
        "000b0a0c050d0e18000d0a0c050b0e18000b0e0d050a0c19000a0e0c050d0b19000c0b0d050a0e1a000b0e0c050a0d1a" +
        "000d0e0c050a0b1b000b0d0e050c0a1b000b0c0d050a0e1c000d0b0c050e0a1c000a0c0d050e0b1d000a0d0e050c0b1d" +
        "000e0b0c050a0d1e000a0c0b050e0d1e000b0d0c050e0a1f000b0e0d050c0a1f000d0a0c050b0e20000e0c0d050a0b20" +
        "000b0e0d050c0a21000a0c0d050b0e21000d0b0c050a0e22000b0d0e050c0a22000d0a0e050c0b23000d0c0a050e0b23" +
        "000a0c0e050d0b24000d0a0b050c0e24000e0a0d050b0c25000a0d0c050b0e25000d0c0b050e0a26000d0a0c050e0b26" +
        "000b0e0c050d0a27000d0a0c050b0e27000b0d0c050a0e28000e0d0a050c0b28000d0e0a050c0b29000e0b0c050d0a29" +
        "000d0b0e050c0a2a000b0a0e050c0d2a000b0c0a050d0e2b000a0d0c050e0b2b000c0b0a050e0d2c000b0a0e050d0c2c" +
        "000e0c0d050b0a2d000d0a0b050c0e2d000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f" +
        "000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f" +
        "000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f" +
        "000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f000a0d0c050e0b0f" +
        "000a0e0c060d0b33000c0b0d060a0e34000a0c0e060b0d35000d0b0a060c0e36000a0e0c060d0b37000e0c0a060b0d38" +
        "000b0d0c060e0a39000c0d0a060e0b3a000d0a0c060e0b3b000c0b0d060e0a3c000a0d0c060e0b3d000a0e0b060c0d3e" +
        "000a0e0c060d0b33000c0b0d060a0e34000a0c0e060b0d35000d0b0a060c0e36000a0e0c060d0b37000e0c0a060b0d38" +
        "000b0d0c060e0a39000c0d0a060e0b3a000d0a0c060e0b3b000c0b0d060e0a3c000a0d0c060e0b3d000a0e0b060c0d3e");

    private static byte[] _weaponClasses = [];

    public static void UseWeaponFile(ReadOnlySpan<byte> file)
    {
        if (file.Length < sizeof(int))
            throw new InvalidDataException("The weapon class table is truncated.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(file);
        if (count is <= 0 or > 0x21E || file.Length < sizeof(int) + (count - 1) * WeaponRecordLength + 4)
            throw new InvalidDataException($"The weapon class table holds {count} records in {file.Length} bytes.");
        var classes = new byte[count * 2];
        for (var id = 0; id < count; id++)
        {
            var record = file.Slice(sizeof(int) + id * WeaponRecordLength);
            classes[id * 2] = record[2];
            classes[id * 2 + 1] = record[3];
        }
        _weaponClasses = classes;
    }

    public static void Load(string clientRoot)
    {
        var path = Path.Combine(Path.GetFullPath(clientRoot), "LoadData", "4002", "00000002.bin");
        if (File.Exists(path))
            UseWeaponFile(File.ReadAllBytes(path));
    }

    public static int LayoutOf(ushort weaponId)
    {
        if (weaponId * 2 + 1 >= _weaponClasses.Length)
            return 0;
        return LayoutOf(_weaponClasses[weaponId * 2], _weaponClasses[weaponId * 2 + 1]);
    }

    /// <summary>The weapon class of a weapon id; 0 outside the table.</summary>
    public static byte ClassOf(ushort weaponId) =>
        weaponId * 2 + 1 < _weaponClasses.Length ? _weaponClasses[weaponId * 2] : (byte)0;

    public static int LayoutOf(byte weaponClass, byte subClass) => weaponClass switch
    {
        >= 1 and <= 31 => weaponClass * 2 + subClass - 2,
        >= 0xAD and <= 0xC4 => weaponClass - 0x59,
        _ => 0,
    };

    public const byte AdvancedFifteenSource = 0x23;

    public static byte RawType(int layout, int position)
    {
        if (layout is < 0 or >= LayoutCount || position is < 0 or >= Positions)
            throw new ArgumentOutOfRangeException(nameof(layout));
        return Layouts[layout * Positions + position];
    }

    /// <summary>The upgrade type the client resolves at the position its flask count points at.</summary>
    public static byte TypeAt(int layout, int flasks, int colour, int attackLevel)
    {
        if (flasks is < 1 or > MaximumFlasks || colour is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(flasks));
        var type = RawType(layout, flasks);
        return type switch
        {
            >= 10 and <= 14 => (byte)(2 + colour),
            >= 15 and <= 62 when attackLevel < 3 => 7,
            AdvancedFifteenSource => 15,
            _ => type,
        };
    }
}
