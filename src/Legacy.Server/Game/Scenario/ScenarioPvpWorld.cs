using Legacy.Server.Configuration;

namespace Legacy.Server.Game.Scenario;

/// <summary>The world of the PvP rows of a scenario 10 character (<see cref="ScenarioPvpWorldTestingRule"/>).</summary>
public static class ScenarioPvpWorld
{
    private static ScenarioPvpWorldTestingRule _rule = ScenarioPvpWorldTestingRule.Preview;

    /// <summary>The rule (set once at start, in the town and in the Battle process).</summary>
    public static void Use(ScenarioPvpWorldTestingRule rule) =>
        _rule = Enum.IsDefined(rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.scenarioPvpWorld must be preview or scenario.");

    public static ScenarioPvpWorldTestingRule Rule => _rule;

    /// <summary>
    /// Whether the PvP rows take <see cref="World"/>: the rule is scenario and the process runs scenario 10 under retail.
    /// </summary>
    public static bool Active => _rule == ScenarioPvpWorldTestingRule.Scenario && ScenarioTen.Active;

    /// <summary>
    /// The Force records 5, 7 and 9 (in that order, the order the rows offer them), their capitals, no Campaign underway.
    /// </summary>
    public static CampaignWorld World { get; } = CreateWorld();

    private static CampaignWorld CreateWorld()
    {
        // The capitals of the three rulers as in CampaignWorld.Preview (Cao Cao 5 at Xu Chang, Sun Ce 7 at Chang Sha, Liu Bei 9 at Xia Pi);
        // every other city has no owner (0).
        var cities = Enumerable.Range(0, CampaignWorld.CityCount).Select(_ => new CampaignCity(0)).ToArray();
        cities[CampaignWorld.XuChang] = new CampaignCity(ScenarioTen.CaoCao);
        cities[CampaignWorld.ChangSha] = new CampaignCity(ScenarioTen.SunCe);
        cities[CampaignWorld.XiaPi] = new CampaignCity(ScenarioTen.LiuBei);
        var forces = new[]
        {
            new CampaignForce(ScenarioTen.CaoCao, CampaignWorld.XuChang, CampaignWorld.XuChang),
            new CampaignForce(ScenarioTen.SunCe, CampaignWorld.ChangSha, CampaignWorld.ChangSha),
            new CampaignForce(ScenarioTen.LiuBei, CampaignWorld.XiaPi, CampaignWorld.XiaPi),
            new CampaignForce(0, 0, 0),
            new CampaignForce(0, 0, 0),
        };
        return new CampaignWorld(cities, forces, []);
    }

    /// <summary>
    /// The kingdom Force of a Force's camp (camp 1 Wei 13, camp 2 Wu 2, camp 3 Shu 3), the Force whose pairs name the battlefields of
    /// <see cref="ConfrontWireCodec.PairBattlefield"/>.
    /// </summary>
    public static byte Kingdom(byte force) => CityForceRecords.CampOf(force) switch
    {
        1 => CampaignWorld.Wei,
        2 => CampaignWorld.Wu,
        3 => CampaignWorld.Shu,
        _ => force,
    };

    /// <summary>Two Forces of one camp (03:01 server type, <see cref="CityForceRecords.CampOf"/>): one side on the client.</summary>
    public static bool SameCamp(byte first, byte second) => CityForceRecords.CampOf(first) == CityForceRecords.CampOf(second);

    /// <summary>The start line, or null under preview (no line).</summary>
    public static string? StartLine(ScenarioPvpWorldTestingRule rule) => rule == ScenarioPvpWorldTestingRule.Preview
        ? null
        : "Scenario PvP world: scenario (under scenario 10 the Melee rows, the Quick Melee and the Arena's opposing rows offer the other " +
          "two of the Forces 5 / 7 / 9: 5 and 9 on Chang Ban, 5 and 7 on Ru Xu Kou, 7 and 9 on Ling Ling; a Melee room of two Forces of " +
          "one camp is refused; the Campaign keeps its own world).";
}
