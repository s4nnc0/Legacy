using Legacy.Server.Configuration;

namespace Legacy.Server.Game.Scenario;

public static class ScenarioTen
{
    /// <summary>The scenario id of World Selection and of the 02:03 world record.</summary>
    public const byte ScenarioId = 10;

    public const byte CaoCao = 5, SunCe = 7, LiuBei = 9;

    /// <summary>Whether the process runs scenario 10 under retail (<see cref="ProgressionRules.ScenarioId"/>, set at the start).</summary>
    public static bool Active => ProgressionRules.Retail && ProgressionRules.ScenarioId == ScenarioId;

    /// <summary>The force table of the 02:03 reply.</summary>
    public static byte[] ForceTable() => [CaoCao, SunCe, LiuBei];

    /// <summary>The text 27 ids of a force's generals in the order of its 02:03 record, the ruler first; empty for another force.</summary>
    public static IReadOnlyList<byte> OfficersOf(byte force) => force switch
    {
        CaoCao => WeiOfficers,
        SunCe => WuOfficers,
        LiuBei => ShuOfficers,
        _ => [],
    };

    private static readonly byte[] WeiOfficers = [13, 5, 23, 41, 6, 30, 7];
    private static readonly byte[] WuOfficers = [34, 18, 15, 8, 33, 39, 40, 42];
    private static readonly byte[] ShuOfficers = [16, 3, 4, 2];

    public static byte OfficerAt(int row, int column)
    {
        if (row is not (CaoCao or SunCe or LiuBei))
            return (byte)(column % 9 + 1);
        var officers = OfficersOf((byte)row);
        return column < officers.Count ? officers[column] : (byte)0;
    }

    /// <summary>The camp of a force of scenario 10: 5 -> 1, 7 -> 2, 9 -> 3, 0 for another force.</summary>
    public static byte CampOf(byte force) => force switch
    {
        CaoCao => 1,
        SunCe => 2,
        LiuBei => 3,
        _ => 0,
    };

    /// <summary>The forces the Peach Nymph's Teleport takes under scenario 10: the three of World Selection.</summary>
    public static bool TeleportForce(byte force) => force is CaoCao or SunCe or LiuBei;

    /// <summary>The battle model selector of a force's ruler under scenario 10.</summary>
    public static bool TryRulerSelector(byte force, out ushort selector)
    {
        selector = force switch
        {
            CaoCao => 63,
            SunCe => 84,
            LiuBei => 66,
            _ => 0,
        };
        return selector != 0;
    }

    // Section 12 (actor, name delta) of the generals; the model is actor + 1 = the text 27 id.
    private static readonly CityCourtyard.General[] WeiGenerals =
    [
        new(12, "Cao Cao", 37), new(4, "Xiahou Dun", 25), new(22, "Xiahou Yuan", 26), new(40, "Cao Ren", 27),
        new(5, "Dian Wei", 33), new(29, "Xu Huang", 30), new(6, "Xu Zhu", 34),
    ];

    private static readonly CityCourtyard.General[] WuGenerals =
    [
        new(33, "Sun Ce", 146), new(17, "Sun Quan", 60), new(14, "Sun Shang Xiang", 149), new(7, "Zhou Yu", 62),
        new(32, "Huang Gai", 63), new(38, "Da Qiao", 67), new(39, "Xiao Qiao", 70), new(41, "Zhou Tai", 72),
    ];

    private static readonly CityCourtyard.General[] ShuGenerals =
    [
        new(15, "Liu Bei", 47), new(2, "Guan Yu", 42), new(3, "Zhang Fei", 43), new(1, "Zhao Yun", 44),
    ];

    /// <summary>The generals of a city's offices under scenario 10, in the order of the force's 02:03 record.</summary>
    public static IReadOnlyList<CityCourtyard.General> GeneralsOf(string city) => city switch
    {
        "Wei" => WeiGenerals,
        "Wu" => WuGenerals,
        "Shu" => ShuGenerals,
        _ => [],
    };

    // Built once on first use; the first one built is kept by every caller (a visit compares its city by its office list).
    private static IReadOnlyList<CityCourtyard.City>? _cities;
    private static Dictionary<int, IReadOnlyList<CityNpc>>? _courtyards;

    /// <summary>
    /// The three courtyards with scenario 10's generals: the offices in handle order take the generals in the order of the force's 02:03
    /// record, the other offices stay empty.
    /// </summary>
    public static IReadOnlyList<CityCourtyard.City> Cities =>
        _cities ?? Interlocked.CompareExchange(ref _cities, BuildCities(), null) ?? _cities!;

    private static IReadOnlyList<CityCourtyard.City> BuildCities() =>
    [
        .. CityCourtyard.Cities.Select(city =>
        {
            var generals = GeneralsOf(city.Name);
            return city with
            {
                Offices = [.. city.Offices.Select((office, index) => office with { Owner = index < generals.Count ? generals[index] : null })],
            };
        }),
    ];

    /// <summary>The courtyard or office scene's city under scenario 10.</summary>
    public static bool TryGetCity(int sceneKey, out CityCourtyard.City city)
    {
        city = Cities.FirstOrDefault(candidate => candidate.CourtyardKey == sceneKey || candidate.OfficeKey == sceneKey)!;
        return city is not null;
    }

    /// <summary>The courtyard's officials and the guards of scenario 10's occupied offices.</summary>
    public static bool TryCourtyardRoster(int sceneKey, out IReadOnlyList<CityNpc> roster)
    {
        var courtyards = _courtyards ?? Interlocked.CompareExchange(ref _courtyards,
            Cities.ToDictionary(city => city.CourtyardKey, city => CityCourtyard.CourtyardRoster(city)), null) ?? _courtyards!;
        return courtyards.TryGetValue(sceneKey, out roster!);
    }

    /// <summary>The start line's part.</summary>
    public static string StartLine() =>
        "Scenario 10: World Selection forces 5 Cao Cao, 7 Sun Ce, 9 Liu Bei (camps 1, 2, 3), " +
        $"generals Wei {WeiOfficers.Length}, Wu {WuOfficers.Length}, Shu {ShuOfficers.Length} with the ruler first; the city scenes " +
        "keep the scenario 3 keys. " + Login.WorldSelection.StartLine();
}
