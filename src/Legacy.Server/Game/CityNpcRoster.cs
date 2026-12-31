namespace Legacy.Server.Game;

/// <summary>What a click on a town NPC starts.</summary>
public enum CityNpcClick
{
    /// <summary>A correlated 0A11 completion without a task; the client opens nothing.</summary>
    Silent,
    /// <summary>A correlated completion, then 7602 with the NPC bound to script entity slot 0.</summary>
    Script,
    /// <summary>The 10:1 row menu of <see cref="CityNpcMenus.RowsFor"/> in place of the completion.</summary>
    Menu
}

/// <summary>One class-01 town NPC.</summary>
public sealed record CityNpc(
    int EntityId,
    string Label,
    ushort NameDelta,
    ushort RoleCode,
    ushort ModelId,
    short X,
    short Z,
    byte Heading,
    CityNpcClick Click,
    int Selector = 0,
    ushort Menu = 0)
{
    public ushort MenuKey => Menu != 0 ? Menu : RoleCode;
}

public static partial class CityNpcRoster
{
    public const byte GroundSnapHeight = 255;

    private const ushort HelpfulWarriorName = 739;
    private const ushort MeleeReceptionistName = 1073;
    private const ushort MarshalName = 7;
    private const ushort SergeantName = 1062;
    private const ushort JiangDingliuName = 263; // Table 24 entry 451, Wei townspeople set 255..292
    private const ushort XunLaowengName = 291; // Table 24 entry 479, same set

    private const ushort HelpfulWarriorRole = 215;
    private const ushort MeleeReceptionistRole = 254;
    private const ushort MarshalRole = 7;
    private const ushort SergeantRole = 238;
    // Townspeople show a name only.
    private const ushort TownspersonRole = 0;

    private const ushort HelpfulWarriorModel = 93;
    private const ushort ArmoredModel = 107;
    private const ushort SergeantModel = 142;
    private const ushort MeleeReceptionistModel = 145;
    private const ushort PeasantModel = 101;

    private const ushort CommonerModel = 106, LabourerModel = 103, TradesmanModel = 101;
    private const ushort WomanModel = 102, GirlModel = WomanModel, ElderModel = 85, GreyElderModel = 94;

    // Script 270120 opens with table-86 strings 271 and 187, the Helpful Warrior's own introduction and question menu.
    public const int HelpfulWarriorScript = TownGuideDialogue.Introduction;

    // House door volume centres from LoadData/4003/0001.
    private const int ShuWestHouseDoorX = 1515, ShuWestHouseDoorZ = 827;
    private const int WeiWestHouseDoorX = 1519, WeiWestHouseDoorZ = 1077;

    // Market service NPCs.
    private const ushort BlacksmithModel = 96, TailorModel = 98, MerchantModel = 105, AntiquesModel = 97, BrokerModel = 99;

    private static readonly Dictionary<int, IReadOnlyList<CityNpc>> Scenes = WithServices(WithCourtyards(WithTown(new()
    {
        // Shu Market, stage 4010.
        [0x00030308] =
        [
            Npc(0x01010201, "Blacksmith", 0, 1, BlacksmithModel, 2467, 2833, 2150, 2450, CityNpcClick.Menu),
            Npc(0x01010202, "Tailor", 1, 2, TailorModel, 1979, 2206, 2150, 2450, CityNpcClick.Menu),
            Npc(0x01010203, "Merchant", 2, 3, MerchantModel, 2242, 2365, 2150, 2450, CityNpcClick.Menu),
            Npc(0x01010204, "Antiques Dealer", 5, 5, AntiquesModel, 1994, 2544, 2150, 2450, CityNpcClick.Menu),
            Npc(0x01010205, "Broker", 6, 6, BrokerModel, 1596, 2117, 2150, 2450, CityNpcClick.Menu),
        ],
        // Shu West Plaza, stage 20000.
        [0x00030302] =
        [
            Npc(0x01010001, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel,
                1553, 955, ShuWestHouseDoorX, ShuWestHouseDoorZ, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010002, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel,
                1197, 1483, 2644, 2203, CityNpcClick.Menu),
            Npc(0x01010003, "Marshal", MarshalName, MarshalRole, ArmoredModel,
                928, 1592, 2644, 2203, CityNpcClick.Menu),
            Npc(0x01010004, "Sergeant", SergeantName, SergeantRole, SergeantModel,
                928, 1722, 2644, 2203, CityNpcClick.Menu),
            .. Group(0x01010010, (1250, 1100, "Bao Ayi", 344, WomanModel), (1285, 1120, "Wei Dayong", 338, CommonerModel),
                (1260, 1145, "Dou Xiaomei", 336, GirlModel)),
            .. Group(0x01010013, (1450, 1300, "Zhou Erniang", 351, WomanModel), (1485, 1320, "Yue Sanlang", 347, TradesmanModel)),
            .. Group(0x01010015, (1300, 1850, "Quan Taitai", 340, WomanModel), (1335, 1870, "Gao Changsheng", 343, LabourerModel),
                (1310, 1895, "Luo Xiaoer", 341, PeasantModel)),
            .. Group(0x01010018, (1650, 2050, "Ling Dayan", 350, CommonerModel), (1685, 2070, "Wang Dasao", 348, WomanModel),
                (1660, 2095, "Liao Dalang", 359, LabourerModel)),
            .. Group(0x0101001B, (1040, 1490, "Lei Laoweng", 367, GreyElderModel)),
            .. Group(0x0101001C, (1230, 2040, "An Taigong", 365, ElderModel)),
        ],
        [0x00030102] =
        [
            Npc(0x01010101, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel,
                1465, 1308, WeiWestHouseDoorX, WeiWestHouseDoorZ, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010102, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel,
                1356, 1483, 2590, 1909, CityNpcClick.Menu),
            Npc(0x01010103, "Marshal", MarshalName, MarshalRole, ArmoredModel,
                1082, 1548, 2590, 1909, CityNpcClick.Menu),
            Npc(0x01010104, "Sergeant", SergeantName, SergeantRole, SergeantModel,
                1082, 1665, 2590, 1909, CityNpcClick.Menu),
            // Walk the routes in CityPedestrians; the positions here are the route starts.
            Npc(0x01010105, "Jiang Dingliu", JiangDingliuName, TownspersonRole, PeasantModel,
                1400, 1720, 1210, 1500, CityNpcClick.Silent),
            Npc(0x01010106, "Xun Laoweng", XunLaowengName, TownspersonRole, GreyElderModel,
                1180, 1620, 1309, 1773, CityNpcClick.Silent),
            .. Group(0x01010110, (1230, 1190, "Lu Ayi", 268, WomanModel), (1265, 1210, "Qiu Dayong", 262, CommonerModel),
                (1240, 1235, "Sun Xiaomei", 260, GirlModel)),
            .. Group(0x01010113, (1420, 1820, "Ye Taitai", 264, WomanModel), (1455, 1830, "Ren Changsheng", 267, LabourerModel),
                (1435, 1860, "Gu Xiaosan", 265, PeasantModel)),
            .. Group(0x01010116, (1500, 1560, "Song Erniang", 275, WomanModel), (1530, 1585, "Zhong Sanlang", 271, TradesmanModel)),
            .. Group(0x01010118, (1380, 1970, "Fei Dayan", 274, CommonerModel), (1410, 1995, "Du Dasao", 272, WomanModel),
                (1385, 2020, "Qiu Dalang", 283, LabourerModel)),
            .. Group(0x0101011B, (1230, 1400, "Wu Yeye", 292, ElderModel)),
            .. Group(0x0101011C, (1070, 1790, "Xu Taigong", 289, GreyElderModel)),
        ],
    })));

    public static IReadOnlyList<CityNpc> ForScene(int sceneKey) =>
        TownOfficerPlacements.Append(sceneKey,
            // testing.progression retail, scenario 10: a courtyard's guards stand at its generals' offices.
            Legacy.Server.Game.Scenario.ScenarioTen.Active && Legacy.Server.Game.Scenario.ScenarioTen.TryCourtyardRoster(sceneKey, out var scenarioTen) ? scenarioTen :
            Scenes.TryGetValue(sceneKey, out var roster) ? roster : []);

    /// <summary>The roster this session sees.</summary>
    public static IReadOnlyList<CityNpc> ForSession(GameSessionContext session, int sceneKey) =>
        CityCourtyard.TryGetOfficeRoster(session, sceneKey, out var office) ? office : CityTownAmbience.Visible(sceneKey, ForScene(sceneKey));

    public static bool TryFind(GameSessionContext session, int sceneKey, int entityId, out CityNpc npc)
    {
        npc = ForSession(session, sceneKey).FirstOrDefault(candidate => candidate.EntityId == entityId)!;
        return npc is not null;
    }

    private static Dictionary<int, IReadOnlyList<CityNpc>> WithCourtyards(Dictionary<int, IReadOnlyList<CityNpc>> scenes)
    {
        foreach (var city in CityCourtyard.Cities)
            scenes.Add(city.CourtyardKey, CityCourtyard.CourtyardRoster(city));
        return scenes;
    }

    public static bool TryFind(int sceneKey, int entityId, out CityNpc npc)
    {
        npc = ForScene(sceneKey).FirstOrDefault(candidate => candidate.EntityId == entityId)!;
        return npc is not null;
    }

    /// <summary>Heading byte facing a point.</summary>
    public static byte HeadingToward(int fromX, int fromZ, int toX, int toZ)
    {
        var degrees = Math.Atan2(-(toX - fromX), toZ - fromZ) * 180.0 / Math.PI;
        var heading = (int)Math.Round(degrees / 2.0);
        heading = ((heading + 90) % 180 + 180) % 180 - 90;
        return unchecked((byte)(sbyte)heading);
    }

    /// <summary>
    /// Townspeople standing together, each facing the middle of the group; a single member faces nowhere in particular and keeps heading 0.
    /// </summary>
    private static IEnumerable<CityNpc> Group(int firstEntity, params (short X, short Z, string Name, ushort Delta, ushort Model)[] members)
    {
        var centreX = (int)Math.Round(members.Average(member => member.X));
        var centreZ = (int)Math.Round(members.Average(member => member.Z));
        for (var i = 0; i < members.Length; i++)
        {
            var member = members[i];
            var heading = members.Length == 1 ? (byte)0 : HeadingToward(member.X, member.Z, centreX, centreZ);
            yield return new CityNpc(firstEntity + i, member.Name, member.Delta, TownspersonRole, member.Model,
                member.X, member.Z, heading, CityNpcClick.Silent);
        }
    }

    private static CityNpc Npc(int entity, string label, ushort name, ushort role, ushort model,
        short x, short z, int faceX, int faceZ, CityNpcClick click, int selector = 0) =>
        new(entity, label, name, role, model, x, z, HeadingToward(x, z, faceX, faceZ), click, selector);
}
