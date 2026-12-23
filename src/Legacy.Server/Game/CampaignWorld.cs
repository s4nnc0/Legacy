namespace Legacy.Server.Game;

/// <summary>A city of the world map: owning Force and the dword the client stores beside it.</summary>
public sealed record CampaignCity(byte Owner, uint Value = 0);

/// <summary>One of the five Force records of the Campaign entry reply.</summary>
public sealed record CampaignForce(byte Force, byte FirstCity, byte SecondCity);

/// <summary>
/// One of the five fronts of the War Council: the node of its clash on lane <see cref="Lane"/> of the tactical map, a state byte and up to
/// five generals per side with their troops.
/// </summary>
public sealed record CampaignFront(byte Lane, byte Node, byte State,
    IReadOnlyList<ushort> FirstGenerals, IReadOnlyList<ushort> FirstTroops,
    IReadOnlyList<ushort> SecondGenerals, IReadOnlyList<ushort> SecondTroops);

/// <summary>The War Council of a Campaign: the tactical map, the morale of each side and five fronts.</summary>
public sealed record CampaignCouncil(byte TacticalMap, uint FirstMorale, uint SecondMorale, IReadOnlyList<CampaignFront> Fronts)
{
    public const int FrontCount = 5;
    public const int GeneralsPerSide = 5;
    public const int TacticalMapCount = 20;
    public const int LaneCount = 8;
    public const int SafeNodeLimit = 15; // Every lane of 4003/2000.bin has nodes 0..14
}

/// <summary>A Campaign underway.</summary>
public sealed record CampaignEvent(uint Id, byte Battlefield, byte FirstForce, byte SecondForce)
{
    public CampaignCouncil? Council { get; init; }

    public bool Involves(byte force) => force != 0 && (force == FirstForce || force == SecondForce);

    public byte OpponentOf(byte force) => force == FirstForce ? SecondForce : FirstForce;
}

/// <summary>The world the Campaign entry describes: 30 city owners, the five Force records and the Campaigns underway.</summary>
public sealed class CampaignWorld
{
    public const int CityCount = 30; // String table 24, 100..129
    public const int BattlefieldCount = 41; // String table 31, 74..114
    public const int ForceRecordCount = 5;
    public const int ListCapacity = 3; // 1202 native list 0x40 = header 4 + 3 * 20

    public CampaignWorld(IReadOnlyList<CampaignCity> cities, IReadOnlyList<CampaignForce> forces,
        IReadOnlyList<CampaignEvent> underway)
    {
        ArgumentNullException.ThrowIfNull(cities);
        ArgumentNullException.ThrowIfNull(forces);
        ArgumentNullException.ThrowIfNull(underway);
        if (cities.Count != CityCount || forces.Count != ForceRecordCount || underway.Count > ListCapacity)
            throw new ArgumentOutOfRangeException(nameof(underway));
        foreach (var force in forces)
            if (force.FirstCity >= CityCount || force.SecondCity >= CityCount)
                throw new ArgumentOutOfRangeException(nameof(forces));
        foreach (var campaign in underway)
        {
            if (campaign.Id == 0 || campaign.Battlefield >= BattlefieldCount || campaign.FirstForce == 0 ||
                campaign.SecondForce == 0 || campaign.FirstForce == campaign.SecondForce)
                throw new ArgumentOutOfRangeException(nameof(underway));
            if (campaign.Council is { } council)
                ValidateCouncil(council);
        }
        if (underway.Select(campaign => campaign.Id).Distinct().Count() != underway.Count)
            throw new ArgumentException("Campaign ids must be unique.", nameof(underway));
        Cities = cities;
        Forces = forces;
        Underway = underway;
    }

    public IReadOnlyList<CampaignCity> Cities { get; }
    public IReadOnlyList<CampaignForce> Forces { get; }
    public IReadOnlyList<CampaignEvent> Underway { get; }

    private static void ValidateCouncil(CampaignCouncil council)
    {
        if (council.TacticalMap >= CampaignCouncil.TacticalMapCount || council.Fronts.Count != CampaignCouncil.FrontCount)
            throw new ArgumentOutOfRangeException(nameof(council));
        foreach (var front in council.Fronts)
        {
            if (front.Lane >= CampaignCouncil.LaneCount || front.Node >= CampaignCouncil.SafeNodeLimit ||
                front.FirstGenerals.Count > CampaignCouncil.GeneralsPerSide || front.SecondGenerals.Count > CampaignCouncil.GeneralsPerSide ||
                front.FirstTroops.Count != front.FirstGenerals.Count || front.SecondTroops.Count != front.SecondGenerals.Count)
                throw new ArgumentOutOfRangeException(nameof(council));
        }
    }

    public bool TryFind(uint id, out CampaignEvent campaign)
    {
        campaign = Underway.FirstOrDefault(candidate => candidate.Id == id)!;
        return campaign is not null;
    }

    // City and battlefield indexes of the names this server uses (string tables 24 and 31).
    public const byte XuChang = 19;
    public const byte ChangSha = 14;
    public const byte XiaPi = 23;
    public const byte LingLing = 10;
    public const byte ChangBan = 17;
    public const byte RuXuKou = 32;

    public static readonly ushort[] CaoCaoGenerals = [13, 5, 6, 7, 23]; // Cao Cao, Xiahou Dun, Dian Wei, Xu Zhu, Xiahou Yuan
    public static readonly ushort[] SunCeGenerals = [34, 18, 8, 42, 15]; // Sun Ce, Sun Quan, Zhou Yu, Zhou Tai, Sun Shang Xiang
    public static readonly ushort[] LiuBeiGenerals = [16, 3, 4, 2, 111]; // Liu Bei, Guan Yu, Zhang Fei, Zhao Yun, officer Jian Yong

    // Forces the World Selection screen gives characters of this scenario (Character.Force).
    public const byte Wei = 13;
    public const byte Wu = 2;
    public const byte Shu = 3;

    public static CampaignWorld Preview { get; } = CreatePreview();

    private static CampaignWorld CreatePreview()
    {
        var cities = Enumerable.Range(0, CityCount).Select(_ => new CampaignCity(0)).ToArray();
        cities[XuChang] = new CampaignCity(Wei);
        cities[ChangSha] = new CampaignCity(Wu);
        cities[XiaPi] = new CampaignCity(Shu);
        var forces = new[]
        {
            new CampaignForce(Wei, XuChang, XuChang),
            new CampaignForce(Wu, ChangSha, ChangSha),
            new CampaignForce(Shu, XiaPi, XiaPi),
            new CampaignForce(0, 0, 0),
            new CampaignForce(0, 0, 0),
        };
        return new CampaignWorld(cities, forces,
        [
            new CampaignEvent(1, RuXuKou, Wei, Wu) { Council = PreviewCouncil(RuXuKou, CaoCaoGenerals, SunCeGenerals) },
            new CampaignEvent(2, LingLing, Shu, Wu) { Council = PreviewCouncil(LingLing, LiuBeiGenerals, SunCeGenerals) },
            new CampaignEvent(3, ChangBan, Wei, Shu) { Council = PreviewCouncil(ChangBan, CaoCaoGenerals, LiuBeiGenerals) },
        ]);
    }

    /// <summary>A council at the start of a Campaign.</summary>
    private static CampaignCouncil PreviewCouncil(byte battlefield, ushort[] first, ushort[] second)
    {
        byte[] lanes = [0, 2, 4, 6, 1];
        byte[] nodes = [7, 7, 7, 7, 11];
        var fronts = Enumerable.Range(0, CampaignCouncil.FrontCount).Select(front => new CampaignFront(
            lanes[front], nodes[front], 0x20,
            [first[front]], [18000], [second[front]], [18000])).ToArray();
        return new CampaignCouncil((byte)(battlefield % CampaignCouncil.TacticalMapCount), 1000, 1000, fronts);
    }
}
