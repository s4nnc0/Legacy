namespace Legacy.Server.Game;

/// <summary>Town NPCs of every plaza and Market of the three cities.</summary>
public static partial class CityNpcRoster
{
    // Table 24: Clerk 140, Messenger 1054 (role 225), Petty Official 740, Customer 741, Master Craftsman 1070.
    private const ushort ClerkName = 140, MessengerName = 1054, PettyOfficialName = 740, CustomerName = 741, MasterCraftsmanName = 1070;
    private const ushort BlacksmithName = 0, TailorName = 1, MerchantName = 2, AntiquesName = 5, BrokerName = 6;
    public const ushort ClerkRole = 100, MessengerRole = 225;
    private const ushort BlacksmithRole = 1, TailorRole = 2, MerchantRole = 3, AntiquesRole = 5, BrokerRole = 6;
    // The Petty Official guides like the Helpful Warrior and carries the same question-mark marker.
    private const ushort PettyOfficialRole = HelpfulWarriorRole;
    // Section 12: actor 69 Messenger wears model 139.
    private const ushort MessengerModel = 139, PettyOfficialModel = 90, MasterCraftsmanModel = 140, ClerkModel = 95;

    public const int MessengerScript = 270140;
    public const int PettyOfficialScript = TownGuideDialogue.MarketOfficial;
    public const int BlacksmithCustomerScript = 270110, TailorCustomerScript = 270112, MerchantCustomerScript = 270114,
        AntiquesCustomerScript = 270116, BrokerCustomerScript = 270118;

    /// <summary>NPCs added to the scene rosters.</summary>
    private static Dictionary<int, IReadOnlyList<CityNpc>> TownAdditions() => new()
    {
        // Wei West Plaza
        [0x00030102] =
        [
            Npc(0x01010107, "Clerk", ClerkName, ClerkRole, ClerkModel, 1573, 2034, 2488, 1634, CityNpcClick.Menu),
            Npc(0x01010108, "Messenger", MessengerName, MessengerRole, MessengerModel, 1688, 2034, 2488, 1634, CityNpcClick.Script, MessengerScript),
        ],
        // Wei Central Plaza
        [0x00030103] =
        [
            Npc(0x01010C01, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 2723, 2905, 2873, 2875, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010C02, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2371, 1873, 2117, 1955, CityNpcClick.Menu),
            Npc(0x01010C03, "Marshal", MarshalName, MarshalRole, ArmoredModel, 2100, 1960, 2117, 1955, CityNpcClick.Menu),
            Npc(0x01010C04, "Sergeant", SergeantName, SergeantRole, SergeantModel, 2100, 2084, 2117, 1955, CityNpcClick.Menu),
            Npc(0x01010C05, "Clerk", ClerkName, ClerkRole, ClerkModel, 1943, 3148, 2117, 1955, CityNpcClick.Menu),
            Npc(0x01010C06, "Messenger", MessengerName, MessengerRole, MessengerModel, 1944, 3248, 2117, 1955, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010C07, (2078, 1572, "Yao Shushu", 255, CommonerModel), (2040, 1570, "Jin Lian", 256, WomanModel), (2062, 1538, "Lu Xiaode", 257, TradesmanModel)),
            .. Group(0x01010C0A, (1758, 1812, "Ding Sanjie", 258, WomanModel), (1722, 1788, "Zeng Xiaolong", 259, LabourerModel)),
            .. Group(0x01010C0C, (1678, 2212, "Shi Xiaoyan", 261, GirlModel), (1642, 2188, "Suo Jiejie", 266, WomanModel)),
            .. Group(0x01010C0E, (2420, 1400, "Jin Chongwu", 269, LabourerModel)),
            .. Group(0x01010C0F, (1700, 1400, "Tao Feifei", 270, WomanModel)),
            Npc(0x01010C10, "Yan Liu", 273, TownspersonRole, CommonerModel, 2060, 2280, 2003, 2493, CityNpcClick.Silent),
            Npc(0x01010C11, "Qian Xiaowu", 276, TownspersonRole, PeasantModel, 2480, 1980, 2423, 2193, CityNpcClick.Silent),
        ],
        // Wei East Plaza
        [0x00030104] =
        [
            Npc(0x01010D01, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 1732, 1224, 1713, 1077, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010D02, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2191, 1553, 1938, 1523, CityNpcClick.Menu),
            Npc(0x01010D03, "Marshal", MarshalName, MarshalRole, ArmoredModel, 1920, 1640, 1938, 1523, CityNpcClick.Menu),
            Npc(0x01010D04, "Sergeant", SergeantName, SergeantRole, SergeantModel, 1920, 1764, 1938, 1523, CityNpcClick.Menu),
            Npc(0x01010D05, "Clerk", ClerkName, ClerkRole, ClerkModel, 2996, 1559, 1938, 1523, CityNpcClick.Menu),
            Npc(0x01010D06, "Messenger", MessengerName, MessengerRole, MessengerModel, 3096, 1558, 1938, 1523, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010D07, (2618, 1492, "Yuan Hua", 277, WomanModel), (2580, 1490, "Su Laogong", 278, ElderModel), (2602, 1458, "Cai Wu", 279, CommonerModel)),
            .. Group(0x01010D0A, (1338, 1212, "Huang Xiaojie", 280, GirlModel), (1302, 1188, "Wen Xiaoliu", 281, PeasantModel)),
            .. Group(0x01010D0C, (938, 1292, "Ling E", 282, WomanModel), (902, 1268, "Jiao Dajiu", 284, TradesmanModel)),
            .. Group(0x01010D0E, (2840, 840, "Cao Taitai", 285, WomanModel)),
            .. Group(0x01010D0F, (2520, 1720, "Kong Shaosi", 286, PeasantModel)),
            Npc(0x01010D10, "Fei Yun", 287, TownspersonRole, WomanModel, 1680, 1380, 1836, 1536, CityNpcClick.Silent),
            Npc(0x01010D11, "Ruan Changlao", 288, TownspersonRole, GreyElderModel, 2220, 1800, 2440, 1800, CityNpcClick.Silent),
        ],
        [0x00030108] =
        [
            Npc(0x01010E01, "Blacksmith", BlacksmithName, BlacksmithRole, BlacksmithModel, 2417, 2799, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E02, "Tailor", TailorName, TailorRole, TailorModel, 2018, 2216, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E03, "Merchant", MerchantName, MerchantRole, MerchantModel, 2242, 2365, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E04, "Antiques Dealer", AntiquesName, AntiquesRole, AntiquesModel, 1994, 2544, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E05, "Broker", BrokerName, BrokerRole, BrokerModel, 1581, 2018, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E06, "Petty Official", PettyOfficialName, PettyOfficialRole, PettyOfficialModel, 2248, 1668, 2236, 2233, CityNpcClick.Script, PettyOfficialScript),
            Npc(0x01010E07, "Customer", CustomerName, TownspersonRole, CommonerModel, 2399, 2742, 2417, 2799, CityNpcClick.Script, BlacksmithCustomerScript),
            Npc(0x01010E08, "Customer", CustomerName, TownspersonRole, WomanModel, 2078, 2221, 2018, 2216, CityNpcClick.Script, TailorCustomerScript),
            Npc(0x01010E09, "Customer", CustomerName, TownspersonRole, TradesmanModel, 2239, 2305, 2242, 2365, CityNpcClick.Script, MerchantCustomerScript),
            Npc(0x01010E0A, "Customer", CustomerName, TownspersonRole, WomanModel, 2031, 2497, 1994, 2544, CityNpcClick.Script, AntiquesCustomerScript),
            Npc(0x01010E0B, "Customer", CustomerName, TownspersonRole, LabourerModel, 1628, 2019, 1581, 2018, CityNpcClick.Script, BrokerCustomerScript),
        ],
        [0x00030202] =
        [
            Npc(0x01010701, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 1754, 1764, 1724, 1614, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010702, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2431, 2133, 2313, 2043, CityNpcClick.Menu),
            Npc(0x01010703, "Marshal", MarshalName, MarshalRole, ArmoredModel, 2160, 2220, 2313, 2043, CityNpcClick.Menu),
            Npc(0x01010704, "Sergeant", SergeantName, SergeantRole, SergeantModel, 2160, 2344, 2313, 2043, CityNpcClick.Menu),
            Npc(0x01010705, "Clerk", ClerkName, ClerkRole, ClerkModel, 3039, 1229, 2313, 2043, CityNpcClick.Menu),
            Npc(0x01010706, "Messenger", MessengerName, MessengerRole, MessengerModel, 3039, 1129, 2313, 2043, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010707, (2378, 1592, "Liao Shushu", 293, CommonerModel), (2340, 1590, "Zi Lian", 294, WomanModel), (2362, 1558, "Qin De", 295, TradesmanModel)),
            .. Group(0x0101070A, (1778, 2192, "Gan Wujie", 296, WomanModel), (1742, 2168, "Quan Sanlong", 297, LabourerModel)),
            .. Group(0x0101070C, (2658, 1872, "Xu Xiaomei", 298, GirlModel), (2622, 1848, "Fang Xiaoyan", 299, GirlModel)),
            .. Group(0x0101070E, (2560, 2620, "Xu Dayong", 300, CommonerModel)),
            .. Group(0x0101070F, (2920, 2140, "Sun Dinger", 301, PeasantModel)),
            Npc(0x01010710, "Qian Taitai", 302, TownspersonRole, WomanModel, 2280, 1980, 2089, 2090, CityNpcClick.Silent),
            Npc(0x01010711, "Xie Xiaosan", 303, TownspersonRole, PeasantModel, 2340, 2280, 2531, 2390, CityNpcClick.Silent),
        ],
        // Wu Central Plaza
        [0x00030203] =
        [
            Npc(0x01010801, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 3329, 3776, 3474, 3773, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010802, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 3131, 2853, 2864, 2951, CityNpcClick.Menu),
            Npc(0x01010803, "Marshal", MarshalName, MarshalRole, ArmoredModel, 2860, 2940, 2864, 2951, CityNpcClick.Menu),
            Npc(0x01010804, "Sergeant", SergeantName, SergeantRole, SergeantModel, 2860, 3064, 2864, 2951, CityNpcClick.Menu),
            Npc(0x01010805, "Clerk", ClerkName, ClerkRole, ClerkModel, 2244, 3720, 2864, 2951, CityNpcClick.Menu),
            Npc(0x01010806, "Messenger", MessengerName, MessengerRole, MessengerModel, 2344, 3721, 2864, 2951, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010807, (2558, 2712, "Wen Jiejie", 304, WomanModel), (2520, 2710, "Zou Changsheng", 305, LabourerModel), (2542, 2678, "Song Ayi", 306, WomanModel)),
            .. Group(0x0101080A, (2918, 2512, "Zou Balang", 307, LabourerModel), (2882, 2488, "Han Feifei", 308, WomanModel)),
            .. Group(0x0101080C, (2358, 3072, "Gong Sanlang", 309, TradesmanModel), (2322, 3048, "Jin Dasao", 310, WomanModel)),
            .. Group(0x0101080E, (3380, 2540, "Ji Shiqi", 311, CommonerModel)),
            .. Group(0x0101080F, (2900, 3660, "Dong Dayan", 312, CommonerModel)),
            Npc(0x01010810, "Jiang Erniang", 313, TownspersonRole, WomanModel, 2860, 3240, 2917, 3453, CityNpcClick.Silent),
            Npc(0x01010811, "Jin Xiaoba", 314, TownspersonRole, PeasantModel, 3220, 3000, 3440, 3000, CityNpcClick.Silent),
        ],
        [0x00030204] =
        [
            Npc(0x01010901, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 1494, 1735, 1474, 1588, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010902, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2231, 1913, 1811, 2187, CityNpcClick.Menu),
            Npc(0x01010903, "Marshal", MarshalName, MarshalRole, ArmoredModel, 1960, 2000, 1811, 2187, CityNpcClick.Menu),
            Npc(0x01010904, "Sergeant", SergeantName, SergeantRole, SergeantModel, 1960, 2124, 1811, 2187, CityNpcClick.Menu),
            Npc(0x01010905, "Clerk", ClerkName, ClerkRole, ClerkModel, 2641, 1631, 1811, 2187, CityNpcClick.Menu),
            Npc(0x01010906, "Messenger", MessengerName, MessengerRole, MessengerModel, 2641, 1531, 1811, 2187, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010907, (1658, 2372, "Feng Hua", 315, WomanModel), (1620, 2370, "Yue Laogong", 316, ElderModel), (1642, 2338, "Lin Er", 317, CommonerModel)),
            .. Group(0x0101090A, (1378, 2132, "Kang Xiaojie", 318, GirlModel), (1342, 2108, "Jiang Xiaosan", 319, PeasantModel)),
            .. Group(0x0101090C, (2338, 2612, "Lan Ling", 320, WomanModel), (2302, 2588, "Bai Dalang", 321, LabourerModel)),
            .. Group(0x0101090E, (2440, 2240, "Yang Dajiu", 322, TradesmanModel)),
            .. Group(0x0101090F, (1080, 1840, "Peng Taitai", 323, WomanModel)),
            Npc(0x01010910, "Dai Shaoqi", 324, TownspersonRole, PeasantModel, 2040, 2300, 2253, 2357, CityNpcClick.Silent),
            Npc(0x01010911, "Yun Xiao", 325, TownspersonRole, WomanModel, 1800, 1880, 2020, 1880, CityNpcClick.Silent),
        ],
        [0x00030208] =
        [
            Npc(0x01010F01, "Blacksmith", BlacksmithName, BlacksmithRole, BlacksmithModel, 2337, 2570, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F02, "Tailor", TailorName, TailorRole, TailorModel, 2153, 2167, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F03, "Merchant", MerchantName, MerchantRole, MerchantModel, 2551, 2190, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F04, "Antiques Dealer", AntiquesName, AntiquesRole, AntiquesModel, 2021, 2450, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F05, "Broker", BrokerName, BrokerRole, BrokerModel, 2884, 2872, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F06, "Master Craftsman", MasterCraftsmanName, TownspersonRole, MasterCraftsmanModel, 2316, 2345, 2317, 2188, CityNpcClick.Silent),
            Npc(0x01010F07, "Petty Official", PettyOfficialName, PettyOfficialRole, PettyOfficialModel, 2108, 2313, 2317, 2188, CityNpcClick.Script, PettyOfficialScript),
            Npc(0x01010F08, "Customer", CustomerName, TownspersonRole, CommonerModel, 2334, 2510, 2337, 2570, CityNpcClick.Script, BlacksmithCustomerScript),
            Npc(0x01010F09, "Customer", CustomerName, TownspersonRole, WomanModel, 2252, 2175, 2153, 2167, CityNpcClick.Script, TailorCustomerScript),
            Npc(0x01010F0A, "Customer", CustomerName, TownspersonRole, TradesmanModel, 2506, 2216, 2551, 2190, CityNpcClick.Script, MerchantCustomerScript),
            Npc(0x01010F0B, "Customer", CustomerName, TownspersonRole, WomanModel, 2096, 2410, 2021, 2450, CityNpcClick.Script, AntiquesCustomerScript),
            Npc(0x01010F0C, "Customer", CustomerName, TownspersonRole, LabourerModel, 2846, 2826, 2884, 2872, CityNpcClick.Script, BrokerCustomerScript),
        ],
        // Shu West Plaza
        [0x00030302] =
        [
            Npc(0x01010005, "Clerk", ClerkName, ClerkRole, ClerkModel, 2149, 2135, 2590, 1837, CityNpcClick.Menu),
            Npc(0x01010006, "Messenger", MessengerName, MessengerRole, MessengerModel, 2249, 2135, 2590, 1837, CityNpcClick.Script, MessengerScript),
        ],
        // Shu Central Plaza
        [0x00030303] =
        [
            Npc(0x01010A01, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 2726, 3019, 2873, 2999, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010A02, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2291, 2073, 2056, 2113, CityNpcClick.Menu),
            Npc(0x01010A03, "Marshal", MarshalName, MarshalRole, ArmoredModel, 2020, 2160, 2056, 2113, CityNpcClick.Menu),
            Npc(0x01010A04, "Sergeant", SergeantName, SergeantRole, SergeantModel, 2020, 2284, 2056, 2113, CityNpcClick.Menu),
            Npc(0x01010A05, "Clerk", ClerkName, ClerkRole, ClerkModel, 1944, 3274, 2056, 2113, CityNpcClick.Menu),
            Npc(0x01010A06, "Messenger", MessengerName, MessengerRole, MessengerModel, 1944, 3374, 2056, 2113, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010A07, (1998, 1572, "Mao Shushu", 331, CommonerModel), (1960, 1570, "Bai Lian", 332, WomanModel), (1982, 1538, "Tao Wende", 333, TradesmanModel)),
            .. Group(0x01010A0A, (2078, 2732, "Wei Sanjie", 334, WomanModel), (2042, 2708, "Huang Xiaolong", 335, LabourerModel)),
            .. Group(0x01010A0C, (1598, 1732, "Yu Xiaoyan", 337, GirlModel), (1562, 1708, "Xu Dingqi", 339, PeasantModel)),
            .. Group(0x01010A0E, (1420, 2080, "Tian Jiejie", 342, WomanModel)),
            .. Group(0x01010A0F, (2420, 1520, "Guan Shiba", 345, LabourerModel)),
            Npc(0x01010A10, "Ma Feifei", 346, TownspersonRole, WomanModel, 2180, 1920, 2393, 1977, CityNpcClick.Silent),
            Npc(0x01010A11, "Xiang Qilang", 349, TownspersonRole, CommonerModel, 1820, 2040, 1930, 2231, CityNpcClick.Silent),
        ],
        // Shu East Plaza
        [0x00030304] =
        [
            Npc(0x01010B01, "Helpful Warrior", HelpfulWarriorName, HelpfulWarriorRole, HelpfulWarriorModel, 3335, 2044, 3365, 2194, CityNpcClick.Script, HelpfulWarriorScript),
            Npc(0x01010B02, "Melee Receptionist", MeleeReceptionistName, MeleeReceptionistRole, MeleeReceptionistModel, 2471, 1713, 2262, 1766, CityNpcClick.Menu),
            Npc(0x01010B03, "Marshal", MarshalName, MarshalRole, ArmoredModel, 2200, 1800, 2262, 1766, CityNpcClick.Menu),
            Npc(0x01010B04, "Sergeant", SergeantName, SergeantRole, SergeantModel, 2200, 1924, 2262, 1766, CityNpcClick.Menu),
            Npc(0x01010B05, "Clerk", ClerkName, ClerkRole, ClerkModel, 2687, 1294, 2262, 1766, CityNpcClick.Menu),
            Npc(0x01010B06, "Messenger", MessengerName, MessengerRole, MessengerModel, 2587, 1293, 2262, 1766, CityNpcClick.Script, MessengerScript),
            .. Group(0x01010B07, (2818, 2052, "Dai Xiaowu", 352, PeasantModel), (2780, 2050, "Jiao Yuhua", 353, WomanModel), (2802, 2018, "Liang Laogong", 354, ElderModel)),
            .. Group(0x01010B0A, (1658, 1772, "Pei Daer", 355, CommonerModel), (1622, 1748, "Ba Xiaojie", 356, GirlModel)),
            .. Group(0x01010B0C, (2578, 2372, "Lu Xiaoliu", 357, PeasantModel), (2542, 2348, "Chun Ling", 358, WomanModel)),
            .. Group(0x01010B0E, (1640, 1320, "Yan Dajiu", 360, TradesmanModel)),
            .. Group(0x01010B0F, (2960, 2400, "Jia Taitai", 361, WomanModel)),
            Npc(0x01010B10, "Zheng Shaowu", 362, TownspersonRole, PeasantModel, 2400, 1920, 2556, 2076, CityNpcClick.Silent),
            Npc(0x01010B11, "Cui Yun", 363, TownspersonRole, WomanModel, 1980, 1980, 2193, 2037, CityNpcClick.Silent),
        ],
        [0x00030308] =
        [
            Npc(0x01010206, "Petty Official", PettyOfficialName, PettyOfficialRole, PettyOfficialModel, 2313, 1643, 2235, 2232, CityNpcClick.Script, PettyOfficialScript),
            Npc(0x01010207, "Customer", CustomerName, TownspersonRole, CommonerModel, 2445, 2777, 2467, 2833, CityNpcClick.Script, BlacksmithCustomerScript),
            Npc(0x01010208, "Customer", CustomerName, TownspersonRole, WomanModel, 2039, 2212, 1979, 2206, CityNpcClick.Script, TailorCustomerScript),
            Npc(0x01010209, "Customer", CustomerName, TownspersonRole, TradesmanModel, 2239, 2305, 2242, 2365, CityNpcClick.Script, MerchantCustomerScript),
            Npc(0x0101020A, "Customer", CustomerName, TownspersonRole, WomanModel, 2031, 2497, 1994, 2544, CityNpcClick.Script, AntiquesCustomerScript),
            Npc(0x0101020B, "Customer", CustomerName, TownspersonRole, LabourerModel, 1578, 2108, 1596, 2117, CityNpcClick.Script, BrokerCustomerScript),
        ],
    };

    private static Dictionary<int, IReadOnlyList<CityNpc>> WithTown(Dictionary<int, IReadOnlyList<CityNpc>> scenes)
    {
        foreach (var (key, npcs) in TownAdditions())
            scenes[key] = scenes.TryGetValue(key, out var existing) ? [.. existing, .. npcs] : npcs;
        return scenes;
    }
}
