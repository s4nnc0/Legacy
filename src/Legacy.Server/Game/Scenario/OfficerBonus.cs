using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The battle bonus of a character's Officer under <see cref="Configuration.ProgressionTestingRule.Retail"/>, as the client is shown it in
/// its weapon lists.
/// </summary>
public static class OfficerBonus
{
    /// <summary>The header bytes of a weapon list.</summary>
    public const int HeaderLength = 7;

    /// <summary>The battle stats of the header, Attack, Damage, Defense, Life, Musou (texts 18:581..585).</summary>
    public const int Stats = 5;

    /// <summary>The domestic skills, Commerce, Distribution, Military, Technology, Peace (texts 18:1328..1332).</summary>
    public const int Skills = 5;

    /// <summary>LoadData/4003/0000.bin: the officer table is section 8, 49 records of 31 bytes after a u32 count.</summary>
    public const int Section = 8, Records = 49, RecordLength = 31;

    public const int SkillByte = 10, StatByte = 11;

    /// <summary>Texts 18:595..599, the size of each stat's bonus.</summary>
    private static ReadOnlySpan<byte> Sizes => [7, 10, 7, 15, 15];

    private static ReadOnlySpan<byte> Table =>
    [
        0xFF, 0xFF,
        7, 7, // 1 Lieutenant: no skill, no stat
        1, 3, // 2 Zhao Yun: Distribution, Life
        0, 0, // 3 Guan Yu: Commerce, Attack
        2, 4, // 4 Zhang Fei: Military, Musou
        1, 0, // 5 Xiahou Dun: Distribution, Attack
        2, 3, // 6 Dian Wei: Military, Life
        0, 1, // 7 Xu Zhu: Commerce, Damage
        0, 4, // 8 Zhou Yu: Commerce, Musou
        1, 2, // 9 Lu Xun: Distribution, Defense
        2, 1, // 10 Taishi Ci: Military, Damage
        0, 3, // 11 Diao Chan: Commerce, Life
        1, 2, // 12 Zhuge Liang: Distribution, Defense
        4, 4, // 13 Cao Cao: Peace, Musou
        2, 0, // 14 Lu Bu: Military, Attack
        1, 2, // 15 Sun Shang Xiang: Distribution, Defense
        4, 2, // 16 Liu Bei: Peace, Defense
        4, 3, // 17 Sun Jian: Peace, Life
        4, 0, // 18 Sun Quan: Peace, Attack
        4, 1, // 19 Dong Zhuo: Peace, Damage
        4, 0, // 20 Yuan Shao: Peace, Attack
        3, 3, // 21 Ma Chao: Technology, Life
        1, 3, // 22 Huang Zhong: Distribution, Life
        3, 1, // 23 Xiahou Yuan: Technology, Damage
        3, 4, // 24 Zhang Liao: Technology, Musou
        1, 4, // 25 Sima Yi: Distribution, Musou
        0, 3, // 26 Lu Meng: Commerce, Life
        3, 0, // 27 Gan Ning: Technology, Attack
        3, 1, // 28 Jiang Wei: Technology, Damage
        4, 3, // 29 Zhang Jiao: Peace, Life
        3, 1, // 30 Xu Huang: Technology, Damage
        0, 1, // 31 Zhang He: Commerce, Damage
        1, 4, // 32 Zhen Ji: Distribution, Musou
        2, 1, // 33 Huang Gai: Military, Damage
        3, 0, // 34 Sun Ce: Technology, Attack
        2, 0, // 35 Wei Yan: Military, Attack
        0, 4, // 36 Pang Tong: Commerce, Musou
        4, 3, // 37 Meng Huo: Peace, Life
        2, 1, // 38 Zhu Rong: Military, Damage
        3, 0, // 39 Da Qiao: Technology, Attack
        1, 2, // 40 Xiao Qiao: Distribution, Defense
        0, 2, // 41 Cao Ren: Commerce, Defense
        1, 1, // 42 Zhou Tai: Distribution, Damage
        0, 2, // 43 Yue Ying: Commerce, Defense
        4, 1, // 44 Cao Pi: Peace, Damage
        2, 2, // 45 Pang De: Military, Defense
        2, 4, // 46 Ling Tong: Military, Musou
        2, 0, // 47 Guan Ping: Military, Attack
        3, 1, // 48 Xing Cai: Technology, Damage
        3, 4, // 49 Zuo Ci: Technology, Musou
    ];

    private static readonly string[] StatNames = ["Attack", "Damage", "Defense", "Life", "Musou"];
    private static long _lastWarning = long.MinValue;

    /// <summary>The keys the table holds, 0..49.</summary>
    public static int Officers => Table.Length / 2;

    /// <summary>The size of a stat's bonus (texts 18:595..599); 0 for anything but 0..4.</summary>
    public static byte SizeOf(int stat) => (uint)stat < Stats ? Sizes[stat] : (byte)0;

    /// <summary>The battle stat of an Officer: 0..4, or −1 for a key without a record or a stat beyond 4.</summary>
    public static int StatOf(byte officer) => officer < Officers && Table[2 * officer + 1] < Stats ? Table[2 * officer + 1] : -1;

    /// <summary>The domestic skill of an Officer: 0..4, or −1 for a key without a record or a skill beyond 4.</summary>
    public static int SkillOf(byte officer) => officer < Officers && Table[2 * officer] < Skills ? Table[2 * officer] : -1;

    /// <summary>The ruler a force serves (text 27 index), 0 for a force no World Selection row names.</summary>
    public static byte RulerOf(byte force) => HouseIntroductionRulers.TryGet(force, out var ruler) ? (byte)ruler : (byte)0;

    /// <summary>The Officer whose bonus applies: the shown Officer (2..51), else the ruler of the character's force.</summary>
    public static byte OfficerOf(byte shownOfficer, byte force) => shownOfficer != 0 ? shownOfficer : RulerOf(force);

    /// <summary>The seven header bytes for <paramref name="officer"/>: its stat's byte at the stat's size, every other byte 0.</summary>
    public static byte[] BattleHeader(byte officer)
    {
        var header = new byte[HeaderLength];
        var stat = StatOf(officer);
        if (stat >= 0)
            header[stat] = Sizes[stat];
        return header;
    }

    public const sbyte DomesticBonus = 10;

    /// <summary>The five domestic bonuses Character Info is shown.</summary>
    public static IReadOnlyList<sbyte> WithDomestic(IReadOnlyList<sbyte> stored, byte officer)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var skill = SkillOf(officer);
        if (skill < 0)
            return stored;
        var shown = new sbyte[Skills];
        for (var index = 0; index < Skills; index++)
        {
            var value = index < stored.Count ? stored[index] : 0;
            shown[index] = (sbyte)Math.Clamp(index == skill ? value + DomesticBonus : value, sbyte.MinValue, sbyte.MaxValue);
        }
        return Array.AsReadOnly(shown);
    }

    /// <summary>The bonus in words, for the log.</summary>
    public static string Describe(byte officer) =>
        StatOf(officer) is var stat and >= 0 ? $"Officer {officer}: {StatNames[stat]} +{Sizes[stat]}" : $"Officer {officer}: none";

    /// <summary>The wire offset of the seven header bytes in <paramref name="packet"/>, or −1.</summary>
    public static int HeaderOffset(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 10 || BinaryPrimitives.ReadInt32BigEndian(packet[6..]) < 0)
            return -1;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var task = packet.Length >= 12 ? BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) : -1;
        var offset = opcode switch
        {
            (ushort)GameOpcode.SceneTaskData => task switch
            {
                4 or 140 or 141 or 142 or 322 => 21,
                105 or 456 => 31,
                108 => 25,
                115 => 20,
                132 when packet.Length >= 17 && BinaryPrimitives.ReadUInt32BigEndian(packet[13..]) == 1 => 32,
                228 or 229 => 30,
                235 => 24,
                319 or 320 or 457 => 20,
                _ => -1,
            },
            (ushort)GameOpcode.SceneTaskAction when task is 105 or 456 && packet.Length > 12 && packet[12] != 0 => 17,
            0x0331 or 0x0332 => 10,
            0x0334 => 15,
            _ => -1,
        };
        return offset >= 0 && offset + HeaderLength <= packet.Length ? offset : -1;
    }

    public static byte[] WithHeader(byte[] packet, int offset, ReadOnlySpan<byte> header, out bool unexpected)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (header.Length != HeaderLength)
            throw new ArgumentException($"A header is {HeaderLength} bytes.", nameof(header));
        unexpected = false;
        var at = packet.AsSpan(offset, HeaderLength);
        if (at.SequenceEqual(header))
            return packet;
        if (at.IndexOfAnyExcept((byte)0) >= 0)
        {
            unexpected = true;
            return packet;
        }
        var copy = packet.ToArray();
        header.CopyTo(copy.AsSpan(offset));
        return copy;
    }

    /// <summary>
    /// The Officer whose bonus <paramref name="shown"/> gets: its Officer, else the ruler of the character's force (one read of the
    /// character, only then).
    /// </summary>
    public static byte OfficerFor(ProgressSnapshot shown, IGameRepository repository, int accountId, int characterId)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(repository);
        if (shown.Officer != 0)
            return shown.Officer;
        if (accountId <= 0 || characterId <= 0)
            return 0;
        try
        {
            return RulerOf(repository.GetCharacter(accountId, characterId)?.Force ?? 0);
        }
        catch (Exception exception) when (!PeerCompanions.IsFatal(exception))
        {
            Warn($"Progression: the force of character {characterId} was not read ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); its weapon lists carry no Officer bonus.");
            return 0;
        }
    }

    public static string? Check(ReadOnlySpan<byte> database)
    {
        if (database.Length < 4)
            return "the file is shorter than its section count";
        var sections = BinaryPrimitives.ReadInt32LittleEndian(database);
        var directory = 4L + 4L * sections;
        if (sections <= Section || database.Length < directory)
            return $"the file has {sections} sections";
        var start = directory + BinaryPrimitives.ReadInt32LittleEndian(database[(4 + 4 * Section)..]);
        var end = sections > Section + 1 ? directory + BinaryPrimitives.ReadInt32LittleEndian(database[(4 + 4 * (Section + 1))..]) : database.Length;
        if (start < directory || end < start || end > database.Length)
            return $"section {Section} lies outside the file ({start}..{end})";
        var section = database[(int)start..(int)end];
        if (section.Length < 4 || BinaryPrimitives.ReadInt32LittleEndian(section) != Records || section.Length != 4 + Records * RecordLength)
            return $"section {Section} is not {Records} records of {RecordLength} bytes ({section.Length} bytes)";
        var seen = new bool[Officers];
        for (var index = 0; index < Records; index++)
        {
            var record = section.Slice(4 + index * RecordLength, RecordLength);
            var key = BinaryPrimitives.ReadUInt16LittleEndian(record);
            if (key == 0 || key >= Officers || seen[key])
                return $"record {index} has the key {key}";
            seen[key] = true;
            if (record[SkillByte] != Table[2 * key] || record[StatByte] != Table[2 * key + 1])
                return $"key {key} has the skill {record[SkillByte]} and the stat {record[StatByte]}, the table {Table[2 * key]} and {Table[2 * key + 1]}";
        }
        return null;
    }

    /// <summary>One WARN line, at most one a minute.</summary>
    private static void Warn(string message)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastWarning);
        if (last != long.MinValue && now - last < 60_000)
            return;
        if (Interlocked.CompareExchange(ref _lastWarning, now, last) != last)
            return;
        ConsoleLog.Warning(message);
    }
}
