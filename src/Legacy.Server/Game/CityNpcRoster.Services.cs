namespace Legacy.Server.Game;

/// <summary>Tavern NPCs of the nine taverns and the later Market and plaza services.</summary>
public static partial class CityNpcRoster
{
    private const ushort BarManagerName = 8, BarmaidName = 745, BarkeepName = 1053, HistorianName = 1064,
        TournamentMasterName = 1072, BeauticianName = 1081, PeachNymphName = 1085;
    public const ushort BarManagerRole = 8, BarkeepRole = 224, HistorianRole = 240, TournamentMasterRole = 253,
        BeauticianRole = 260, PeachNymphRole = 263;
    // The Barmaid explains the tavern like the Helpful Warrior explains the town.
    private const ushort BarmaidRole = HelpfulWarriorRole;
    private const ushort BarKeeperModel = 100, BarmaidModel = 104, HistorianModel = 143, TournamentMasterModel = 140,
        BeauticianModel = 147, PeachNymphModel = 151;

    public const int BarmaidScript = 270137, HistorianScript = 270151, TournamentMasterScript = 270158,
        BeauticianCustomerScript = 270197;

    private const short HistorianX = 468, HistorianZ = 548, BarmaidX = 283, BarmaidZ = 322, TournamentMasterX = 215,
        TournamentMasterZ = 472, BarManagerX = 328, BarManagerZ = 248, BarkeepX = 442, BarkeepZ = 248;
    // The hall between the counter and the entrance corridor.
    private const int TavernHallX = 385, TavernHallZ = 400;

    private static IReadOnlyList<CityNpc> Tavern(int firstEntity) =>
    [
        Npc(firstEntity, "Bar Manager", BarManagerName, BarManagerRole, BarKeeperModel, BarManagerX, BarManagerZ,
            BarManagerX, TavernHallZ, CityNpcClick.Menu),
        Npc(firstEntity + 1, "Barkeep", BarkeepName, BarkeepRole, BarKeeperModel, BarkeepX, BarkeepZ,
            BarkeepX, TavernHallZ, CityNpcClick.Menu),
        Npc(firstEntity + 2, "Barmaid", BarmaidName, BarmaidRole, BarmaidModel, BarmaidX, BarmaidZ,
            TavernHallX, TavernHallZ, CityNpcClick.Script, BarmaidScript),
        Npc(firstEntity + 3, "Tournament Master", TournamentMasterName, TournamentMasterRole, TournamentMasterModel,
            TournamentMasterX, TournamentMasterZ, TavernHallX, TavernHallZ, CityNpcClick.Script, TournamentMasterScript),
        Npc(firstEntity + 4, "Historian", HistorianName, HistorianRole, HistorianModel, HistorianX, HistorianZ,
            HistorianX, TavernHallZ, CityNpcClick.Script, HistorianScript),
    ];

    /// <summary>Built on each call so that it does not depend on field initialisation order.</summary>
    private static Dictionary<int, IReadOnlyList<CityNpc>> ServiceAdditions() => new()
    {
        // Wei West Tavern
        [0x00030105] = Tavern(0x01011001),
        // Wei Central Tavern
        [0x00030106] = Tavern(0x01011101),
        // Wei East Tavern
        [0x00030107] = Tavern(0x01011201),
        // Wu West Tavern
        [0x00030205] = Tavern(0x01011301),
        // Wu Central Tavern
        [0x00030206] = Tavern(0x01011401),
        // Wu East Tavern
        [0x00030207] = Tavern(0x01011501),
        // Shu West Tavern
        [0x00030305] = Tavern(0x01011601),
        // Shu Central Tavern
        [0x00030306] = Tavern(0x01011701),
        // Shu East Tavern
        [0x00030307] = Tavern(0x01011801),
        // Wei West Plaza: beside the Melee Receptionist (1356, 1483)
        [0x00030102] =
        [
            Npc(0x01010109, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 1436, 1483, 2590, 1909, CityNpcClick.Menu),
        ],
        // Wei Central Plaza: beside the Melee Receptionist (2371, 1873)
        [0x00030103] =
        [
            Npc(0x01010C12, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2451, 1873, 2117, 1955, CityNpcClick.Menu),
        ],
        // Wei East Plaza: beside the Melee Receptionist (2191, 1553)
        [0x00030104] =
        [
            Npc(0x01010D12, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2271, 1553, 1938, 1523, CityNpcClick.Menu),
        ],
        [0x00030108] =
        [
            Npc(0x01010E0C, "Master Craftsman", MasterCraftsmanName, TownspersonRole, MasterCraftsmanModel, 2240, 2080, 2236, 2233, CityNpcClick.Silent),
            Npc(0x01010E0D, "Beautician", BeauticianName, BeauticianRole, BeauticianModel, 2640, 1920, 2236, 2233, CityNpcClick.Menu),
            Npc(0x01010E0E, "Customer", CustomerName, TownspersonRole, WomanModel, 2613, 1957, 2640, 1920, CityNpcClick.Script, BeauticianCustomerScript),
            Npc(0x01010E0F, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2248, 1756, 2236, 2233, CityNpcClick.Menu),
        ],
        // Wu West Plaza: beside the Melee Receptionist (2431, 2133)
        [0x00030202] =
        [
            Npc(0x01010712, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2506, 2163, 2313, 2043, CityNpcClick.Menu),
        ],
        // Wu Central Plaza: beside the Melee Receptionist (3131, 2853)
        [0x00030203] =
        [
            Npc(0x01010812, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 3211, 2853, 2864, 2951, CityNpcClick.Menu),
        ],
        // Wu East Plaza: beside the Melee Receptionist (2231, 1913)
        [0x00030204] =
        [
            Npc(0x01010912, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2311, 1913, 1811, 2187, CityNpcClick.Menu),
        ],
        [0x00030208] =
        [
            Npc(0x01010F0D, "Beautician", BeauticianName, BeauticianRole, BeauticianModel, 2320, 1920, 2317, 2188, CityNpcClick.Menu),
            Npc(0x01010F0E, "Customer", CustomerName, TownspersonRole, WomanModel, 2319, 1980, 2320, 1920, CityNpcClick.Script, BeauticianCustomerScript),
            Npc(0x01010F0F, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2397, 1645, 2317, 2188, CityNpcClick.Menu),
        ],
        // Shu West Plaza: beside the Melee Receptionist (1197, 1483)
        [0x00030302] =
        [
            Npc(0x01010007, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 1277, 1483, 2644, 2203, CityNpcClick.Menu),
        ],
        // Shu Central Plaza: beside the Melee Receptionist (2291, 2073)
        [0x00030303] =
        [
            Npc(0x01010A12, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2381, 2090, 2056, 2113, CityNpcClick.Menu),
        ],
        // Shu East Plaza: beside the Melee Receptionist (2471, 1713)
        [0x00030304] =
        [
            Npc(0x01010B12, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2551, 1713, 2262, 1766, CityNpcClick.Menu),
        ],
        [0x00030308] =
        [
            Npc(0x0101020C, "Master Craftsman", MasterCraftsmanName, TownspersonRole, MasterCraftsmanModel, 2240, 2080, 2235, 2232, CityNpcClick.Silent),
            Npc(0x0101020D, "Beautician", BeauticianName, BeauticianRole, BeauticianModel, 2440, 2520, 2235, 2232, CityNpcClick.Menu),
            Npc(0x0101020E, "Customer", CustomerName, TownspersonRole, WomanModel, 2405, 2471, 2440, 2520, CityNpcClick.Script, BeauticianCustomerScript),
            Npc(0x0101020F, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2185, 1603, 2235, 2232, CityNpcClick.Menu),
        ],
        // Peach Garden (stages 90010, 90000, 90020).
        [0x00031E03] =
        [
            Npc(0x01011901, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 1987, 1401, 2000, 1269, CityNpcClick.Menu),
            Npc(0x01011902, "Blacksmith", BlacksmithName, BlacksmithRole, BlacksmithModel, 2266, 2539, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011903, "Merchant", MerchantName, MerchantRole, MerchantModel, 2363, 2553, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011904, "Antiques Dealer", AntiquesName, AntiquesRole, AntiquesModel, 2426, 2458, 2000, 1990, CityNpcClick.Menu),
        ],
        [0x00031E02] =
        [
            Npc(0x01011A01, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 2314, 2450, 2387, 2536, CityNpcClick.Menu),
            Npc(0x01011A02, "Blacksmith", BlacksmithName, BlacksmithRole, BlacksmithModel, 1395, 1690, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011A03, "Merchant", MerchantName, MerchantRole, MerchantModel, 1346, 1772, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011A04, "Antiques Dealer", AntiquesName, AntiquesRole, AntiquesModel, 1340, 1861, 2000, 1990, CityNpcClick.Menu),
        ],
        [0x00031E04] =
        [
            Npc(0x01011B01, "Peach Nymph", PeachNymphName, PeachNymphRole, PeachNymphModel, 1629, 2462, 1590, 2538, CityNpcClick.Menu),
            Npc(0x01011B02, "Blacksmith", BlacksmithName, BlacksmithRole, BlacksmithModel, 2066, 1472, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011B03, "Merchant", MerchantName, MerchantRole, MerchantModel, 2008, 1279, 2000, 1990, CityNpcClick.Menu),
            Npc(0x01011B04, "Antiques Dealer", AntiquesName, AntiquesRole, AntiquesModel, 1889, 1385, 2000, 1990, CityNpcClick.Menu),
        ],
    };

    private static Dictionary<int, IReadOnlyList<CityNpc>> WithServices(Dictionary<int, IReadOnlyList<CityNpc>> scenes)
    {
        foreach (var (key, npcs) in ServiceAdditions())
            scenes[key] = scenes.TryGetValue(key, out var existing) ? [.. existing, .. npcs] : npcs;
        return scenes;
    }
}
