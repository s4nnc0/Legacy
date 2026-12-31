using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The testing closet of the House Wardrobe.</summary>
public static class GearCloset
{
    private const ushort TaskId = WardrobeWireCodec.TaskId;
    private const int PageRows = ClientGearCatalog.RowsPerGroup - 1;
    private const int CategoryBase = 10_000;

    private static GearClosetTestingRule _rule = GearClosetTestingRule.Rows;
    private static GearClosetPagesTestingRule _pages = GearClosetPagesTestingRule.Rotate;
    private static ClientGearCatalog? _catalog;
    private static ushort[][][] _lists = [];
    private static readonly ConditionalWeakTable<GameSessionContext, Pager> Pages = new();

    private sealed class Pager
    {
        public int Next;
    }

    public static GearClosetTestingRule Rule => _rule;

    /// <summary>Which rows an opening sends (testing.gearClosetPages); rotate: the next page at every opening.</summary>
    public static GearClosetPagesTestingRule PagesRule => _pages;

    /// <summary>Sets testing.gearClosetPages once at start; a value outside the enum is refused and the rule stays.</summary>
    public static void UsePages(GearClosetPagesTestingRule pages)
    {
        if (!Enum.IsDefined(pages))
            throw new ArgumentOutOfRangeException(nameof(pages), pages, "testing.gearClosetPages must be rotate or fixed.");
        _pages = pages;
    }

    /// <summary>The start line of testing.gearClosetPages.</summary>
    public static string PagesStartLine(GearClosetPagesTestingRule pages, GearClosetTestingRule closet) =>
        $"Wardrobe pages: {pages} (" + (pages == GearClosetPagesTestingRule.Fixed
            ? $"every opening of the House Wardrobe and ESC → Gear lists rows 1..{PageRows} as the first {PageRows} of the closet's " +
              "list, the same at every opening and on every connection; the worn piece keeps its row and is marked there, or " +
              $"follows as row {PageRows + 1} when it is not among them; the other pieces are not listed"
            : $"every new opening of the House Wardrobe lists the next {PageRows} rows of the closet's list, the worn piece first; " +
              "ESC → Gear the first page") +
        (closet == GearClosetTestingRule.Rows ? "; no effect: gearCloset is rows" : "") + ").";

    /// <summary>The rule and the catalog (set once at start); the lists are built once per sex and slot.</summary>
    public static void Use(GearClosetTestingRule rule, ClientGearCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _rule = rule;
        _catalog = catalog;
        _lists = On ? BuildLists(catalog) : [];
    }

    internal static ClientGearCatalog Catalog => _catalog ?? ClientGearCatalog.Empty;

    private static bool On => _rule != GearClosetTestingRule.Rows;

    /// <summary>The piece asks no Status, or (allCapes) one the client holds after a weapon page of the server.</summary>
    public static bool StatusAllowed(ushort id) =>
        GearStats.StatusNeeded(id) is var needed && (needed == 0 ||
            _rule == GearClosetTestingRule.AllCapes && needed <= Battle.WeaponArsenal.Status);

    public static int CountOf(byte gender, ClientGearCategory category) =>
        gender < _lists.Length ? _lists[gender][(int)category].Length : 0;

    /// <summary>The closet's list of a sex and slot, strongest first (empty when the closet is off).</summary>
    public static IReadOnlyList<ushort> ListOf(byte gender, ClientGearCategory category) =>
        gender < _lists.Length ? _lists[gender][(int)category] : [];

    private static ushort[][][] BuildLists(ClientGearCatalog catalog)
    {
        var lists = new ushort[2][][];
        for (byte gender = 0; gender < 2; gender++)
        {
            lists[gender] = new ushort[ClientGearCatalog.GroupCount][];
            for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
            {
                var category = (ClientGearCategory)group;
                var ids = new List<ushort>();
                for (var id = group * CategoryBase; id < (group + 1) * CategoryBase && id <= GearStats.HighestId; id++)
                    if (id != 0 && StatusAllowed((ushort)id) && catalog.IsWearable((ushort)id, category, gender))
                        ids.Add((ushort)id);
                lists[gender][group] = ids
                    .OrderByDescending(id => GearStats.ElementOf(id).Type > 0)
                    .ThenByDescending(id => CoreSum(GearStats.Of(id)))
                    .ThenByDescending(id => GearStats.ElementOf(id).Stars)
                    .ThenBy(id => id)
                    .ToArray();
            }
        }
        return lists;
    }

    private static int CoreSum(GearStatLine line) => line.Attack + line.Damage + line.Defense + line.Life + line.Musou;

    /// <summary>Task 144's data and action when the closet is on; everything else goes on to the Wardrobe.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (((!On || _lists.Length == 0) && !TailorGearStore.Active(repository)) || _catalog is null || packet.Length < 13 ||
            session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != TaskId)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (mode == 0 && Portable(session, world, target)) mode = WardrobeWireCodec.InteractionMode;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return false;
        if (opcode == GameOpcode.SceneTaskData)
        {
            if (packet.Length != 13)
                return false;
            if (GearCrafts.InTown) result = GameProtocolResult.One(GearCrafts.Patch(Roster(session, character, world, sequence, mode, target, repository), repository, character)); else
            result = GameProtocolResult.One(Roster(session, character, world, sequence, mode, target, repository));
            return true;
        }
        if (packet.Length < 15 || BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) is var length && packet.Length != 15 + length)
            return false;
        result = Equip(session, character, world, repository, sequence, mode, target, packet[15..]);
        return true;
    }

    private static byte[] Roster(GameSessionContext session, Character character, WorldSnapshot world, int sequence, byte mode, int target, IGameRepository repository)
    {
        if (session.PendingSceneKey != 0 || mode != WardrobeWireCodec.InteractionMode || !IsWardrobe(session, character, world, target) ||
            character.Gender > 1)
        {
            session.Wardrobe.Clear();
            return WardrobeWireCodec.BuildRosterFailure(sequence);
        }
        if (TailorGearStore.Active(repository))
        {
            try
            {
                var owned = OwnedRows(character, repository, Pages.GetOrCreateValue(session).Next++, wardrobe: true);
                var worn = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
                session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, owned);
                return Write(sequence, character.Gender, owned, worn);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
            {
                session.Wardrobe.Clear();
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Owned wardrobe read failed: {ex.GetType().Name}.");
                return WardrobeWireCodec.BuildRosterFailure(sequence);
            }
        }
        if (_pages == GearClosetPagesTestingRule.Fixed)
            return FixedRoster(session, character, sequence, target);
        var pager = Pages.GetOrCreateValue(session);
        if (HouseLoomSew.TryTakeWardrobePage(session, character, out var sewnPage)) pager.Next = sewnPage;
        var page = pager.Next++;
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = PageOf(_lists[character.Gender][group], equipped[group], page);
        session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, groups);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Wardrobe closet page {page} for character {character.Id}: " +
            $"{string.Join(",", groups.Select(group => group.Length))} rows of " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => _lists[character.Gender][group].Length))}.");
        return Write(sequence, character.Gender, groups, equipped);
    }

    // Virtual entries are offered only in the test Wardrobe, never as purchases or craft records.
    private static readonly ushort[] JpFeatured =
    [
        5904, 5905, 15745, 15746, 22944, 22945, 33103, 33104, 16109, 40598, 40599, 40617, 5753, 5859,
        5861, 5754, 5860, 5862, 15400, 15520, 15522, 15401, 15521, 15523, 22803, 22903, 22905, 22804,
        22904, 22906, 32954, 33056, 33058, 32955, 33057, 33059
    ];
    private static readonly ushort[] JpVariants =
    [
        5845, 5846, 5847, 5848, 5853, 5854, 5855, 5856, 6087, 6088, 6089, 6090, 6091, 6092,
        6093, 6094, 6095, 6096, 6097, 6098, 6211, 6212, 6213, 6214, 6227, 6228, 6229, 6230,
        6231, 6232, 6241, 6242, 6243, 6244, 6245, 6246, 6247, 6248, 6274, 6275, 6444, 6445,
        6446, 6447, 6454, 6455, 6456, 6457, 6458, 6459, 6460, 6461, 6582, 6583, 6590, 6591,
        6593, 6594, 6608, 6609, 7094, 7095, 7096, 7097, 7098, 7099, 7100, 7101, 7102, 7103,
        7104, 7105, 7106, 7107, 7108, 7109, 7110, 7111, 7112, 7113, 7114, 7115, 7116, 7117,
        15492, 15493, 15494, 15495, 15496, 15497, 15498, 15499, 15512, 15513, 15514, 15515, 15516, 15517,
        15718, 15725, 15728, 15932, 15933, 15934, 15935, 15936, 15937, 15938, 15939, 15940, 15941, 15942,
        15943, 15944, 15945, 16061, 16067, 16068, 16101, 16107, 16108, 16110, 16112, 16116, 16227, 16228,
        16229, 16230, 16231, 16232, 16245, 16246, 16247, 16248, 16249, 16250, 16259, 16260, 16261, 16262,
        16263, 16264, 16265, 16266, 16427, 16456, 16457, 16458, 16625, 16626, 16627, 16628, 16641, 16642,
        16643, 16644, 16645, 16646, 16647, 16648, 16654, 16767, 16768, 16769, 16770, 16771, 16772, 16779,
        16784, 16785, 16856, 17245, 17246, 17247, 17248, 17249, 17250, 17251, 17252, 17253, 17254, 17255,
        17256, 17257, 17258, 17259, 17260, 17261, 17262, 17263, 17264, 17265, 17266, 17267, 17268, 22895,
        22896, 22899, 22900, 23108, 23109, 23110, 23111, 23112, 23113, 23226, 23227, 23228, 23229, 23244,
        23245, 23246, 23247, 23248, 23249, 23258, 23259, 23260, 23261, 23262, 23263, 23264, 23265, 23267,
        23294, 23295, 23462, 23463, 23464, 23465, 23474, 23475, 23476, 23477, 23478, 23479, 23480, 23481,
        23486, 23594, 23595, 23596, 23597, 23606, 23607, 23617, 24016, 24017, 24018, 24019, 24020, 24021,
        24022, 24023, 24024, 24025, 24026, 24027, 24028, 24029, 24030, 24031, 24032, 24033, 24034, 24035,
        24036, 24037, 24038, 24039, 33046, 33047, 33050, 33051, 33052, 33053, 33085, 33086, 33268, 33269,
        33270, 33271, 33272, 33273, 33274, 33275, 33388, 33389, 33400, 33401, 33402, 33403, 33404, 33405,
        33414, 33415, 33416, 33417, 33418, 33419, 33420, 33421, 33422, 33423, 33453, 33454, 33621, 33622,
        33623, 33624, 33631, 33632, 33633, 33634, 33635, 33636, 33637, 33638, 33751, 33752, 33763, 33764,
        34171, 34172, 34173, 34174, 34175, 34176, 34177, 34178, 34179, 34180, 34181, 34182, 34183, 34184,
        34185, 34186, 34187, 34188, 34189, 34190, 34191, 34192, 34193, 34194, 5849, 5850, 5851, 5852,
        5857, 5858, 5863, 5864, 5873, 5874, 5875, 5876, 5877, 5878, 5881, 5882, 5883, 5884,
        5885, 5886, 5887, 5888, 5900, 5901, 6060, 6061, 6062, 6063, 6064, 6065, 6066, 6067,
        6068, 6069, 6070, 6071, 6072, 6073, 6074, 6075, 6076, 6077, 6078, 6079, 6080, 6081,
        6082, 6083, 6084, 6085, 6086, 6215, 6216, 6217, 6218, 6221, 6222, 6223, 6224, 6225,
        6226, 6249, 6448, 6449, 6462, 6463, 6464, 6465, 6580, 6581, 6592, 6599, 6600, 6607,
        6610, 6648, 6649, 15500, 15501, 15502, 15503, 15504, 15505, 15506, 15507, 15508, 15509, 15510,
        15511, 15518, 15519, 15524, 15525, 15534, 15535, 15536, 15537, 15538, 15539, 15542, 15543, 15544,
        15545, 15546, 15547, 15719, 15720, 15721, 15722, 15723, 15724, 15726, 15727, 15729, 15741, 15742,
        15901, 15902, 15903, 15904, 15905, 15906, 15907, 15908, 15909, 15910, 15911, 15912, 15913, 15914,
        15915, 15916, 15917, 15918, 15919, 15920, 15921, 15922, 15923, 15924, 15925, 15926, 15927, 15928,
        15929, 15930, 15931, 16060, 16062, 16063, 16065, 16100, 16105, 16106, 16111, 16113, 16233, 16234,
        16235, 16236, 16241, 16242, 16243, 16244, 16454, 16455, 16629, 16630, 16631, 16632, 16649, 16650,
        16651, 16652, 16763, 16764, 16765, 16766, 16796, 16839, 16840, 22897, 22898, 22901, 22902, 22907,
        22908, 22917, 22918, 22919, 22920, 22921, 22922, 22925, 22926, 22927, 22928, 22940, 22941, 23100,
        23101, 23102, 23103, 23104, 23105, 23106, 23107, 23230, 23231, 23232, 23233, 23240, 23241, 23242,
        23243, 23268, 23269, 23466, 23467, 23468, 23469, 23470, 23471, 23482, 23483, 23484, 23485, 23590,
        23591, 23592, 23593, 23602, 23603, 23616, 23654, 23655, 33048, 33049, 33054, 33055, 33060, 33061,
        33070, 33071, 33072, 33073, 33074, 33075, 33078, 33079, 33080, 33081, 33082, 33083, 33084, 33087,
        33099, 33100, 33259, 33260, 33261, 33262, 33263, 33264, 33265, 33266, 33267, 33390, 33391, 33392,
        33393, 33398, 33399, 33424, 33428, 33625, 33626, 33627, 33628, 33639, 33640, 33641, 33642, 33643,
        33644, 33747, 33748, 33749, 33750, 33805, 33806, 5865, 5866, 5867, 5868, 5869, 5870, 5871,
        5872, 6044, 6045, 6046, 6047, 6052, 6053, 6054, 6055, 15526, 15527, 15528, 15529, 15530,
        15531, 15532, 15533, 15885, 15886, 15887, 15888, 15893, 15894, 15895, 15896, 16058, 16059, 16066,
        16098, 16099, 16104, 22909, 22910, 22911, 22912, 22913, 22914, 22915, 22916, 23084, 23085, 23086,
        23087, 23092, 23093, 23094, 23095, 33062, 33063, 33064, 33065, 33066, 33067, 33068, 33069, 33243,
        33244, 33245, 33246, 33251, 33252, 33253, 33254, 16055, 16056, 16057, 16064, 16095, 16096, 16097,
        16102, 16103, 16050, 16051, 16052, 16053, 16054, 16090, 16091, 16092, 16093, 16094, 16045, 16046,
        16047, 16048, 16049, 16085, 16086, 16087, 16088, 16089, 16041, 16042, 16043, 16044, 16081, 16082,
        16083, 16084, 16037, 16038, 16039, 16040, 16077, 16078, 16079, 16080, 16034, 16035, 16036, 16074,
        16075, 16076, 16031, 16032, 16033, 16071, 16072, 16073, 16030, 16070, 40198, 40202, 40210, 40211,
        40272, 40273, 40274, 40275, 40276, 40277, 40278, 40279, 40280, 40281, 40282, 40283, 40284, 40285,
        40286, 40287, 40288, 40289, 40290, 40291, 40292, 40293, 40294, 40295, 40296, 40297, 40298, 40299,
        40300, 40301, 40302, 40303, 40304, 40305, 40306, 40307, 40308, 40309, 40310, 40311, 40312, 40313,
        40314, 40315, 40316, 40317, 40318, 40319, 40324, 40362, 40376, 40438, 40439, 40440, 40498, 40499,
        40501, 40502, 40503, 40504, 40505, 40517, 40532, 40535, 40536, 40537, 40538, 40548, 40549, 40601,
        40602, 40603, 40604, 40605, 40632, 40635, 40636, 40637, 40638
    ];

    internal static ushort[][] OwnedRows(Character character, IGameRepository repository, int page, bool wardrobe = false)
    {
        var groups = TailorGearStore.Groups(repository, character, Catalog);
        var worn = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        // The wardrobe and loom share the saved inventory.
        for (var part = 0; part < groups.Length; part++)
            if (groups[part].Length > ClientGearCatalog.RowsPerGroup)
                groups[part] = PageOf(groups[part], worn[part], page & int.MaxValue);
        return groups;
    }

    internal static byte[] OwnedView(int sequence, Character character, IGameRepository repository) =>
        Write(sequence, character.Gender, OwnedRows(character, repository, 0),
            WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender));

    /// <summary>
    /// ESC → Gear (task 5, view only) with the closet on: the first page, the equipped pieces first and marked worn (the stock roster lists
    /// a worn piece only at +0).
    /// </summary>
    public static byte[]? ViewOf(int sequence, Character character)
    {
        if (!On || _lists.Length == 0 || character.Gender > 1)
            return null;
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        if (_pages == GearClosetPagesTestingRule.Fixed)
            return Write(sequence, character.Gender, FixedGroups(character.Gender, equipped), equipped);
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = PageOf(_lists[character.Gender][group], equipped[group], 0);
        return Write(sequence, character.Gender, groups, equipped);
    }

    /// <summary>
    /// Task 144 under <see cref="GearClosetPagesTestingRule.Fixed"/>: the same rows at every opening, so no pager is kept for the
    /// connection; the rows sent are the ones the Equip resolves the client's picks against.
    /// </summary>
    private static byte[] FixedRoster(GameSessionContext session, Character character, int sequence, int target)
    {
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        var groups = FixedGroups(character.Gender, equipped);
        session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, groups);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Wardrobe closet fixed for character {character.Id}: " +
            $"{string.Join(",", groups.Select(group => group.Length))} rows of " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => _lists[character.Gender][group].Length))}, worn rows " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => FixedRowOf(groups[group], equipped[group])))}.");
        return Write(sequence, character.Gender, groups, equipped);
    }

    private static ushort[][] FixedGroups(byte gender, ushort[] equipped)
    {
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = FixedPageOf(_lists[gender][group], equipped[group]);
        return groups;
    }

    /// <summary>The list's first 89 rows, whatever is worn.</summary>
    public static ushort[] FixedPageOf(ushort[] list, ushort worn)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (GearSlots.Active)
            return GearSlots.FixedPageOf(list, worn);
        var count = Math.Min(list.Length, PageRows);
        var outside = worn != 0 && Array.IndexOf(list, worn, 0, count) < 0;
        var rows = new ushort[count + (outside ? 1 : 0)];
        Array.Copy(list, rows, count);
        if (outside)
            rows[count] = worn;
        return rows;
    }

    /// <summary>The row of the worn piece among the rows sent (1-based), 0 for none: the client's pick for that slot.</summary>
    private static int FixedRowOf(ushort[] rows, ushort worn) => worn == 0 ? 0 : Array.IndexOf(rows, worn) + 1;

    /// <summary>The equipped piece first (when it is wearable), then page <paramref name="page"/> of the list, wrapping.</summary>
    public static ushort[] PageOf(ushort[] list, ushort equipped, int page)
    {
        var rows = new List<ushort>(ClientGearCatalog.RowsPerGroup);
        if (equipped != 0)
            rows.Add(equipped);
        if (list.Length > 0)
        {
            var pages = (list.Length + PageRows - 1) / PageRows;
            var start = page % pages * PageRows;
            for (var index = start; index < list.Length && rows.Count < ClientGearCatalog.RowsPerGroup; index++)
                if (list[index] != equipped)
                    rows.Add(list[index]);
        }
        return [.. rows];
    }

    /// <summary>The Wardrobe's 3,625-byte roster (the layout of <see cref="WardrobeWireCodec.BuildRoster"/>) with these rows.</summary>
    public static byte[] Write(int sequence, byte gender, IReadOnlyList<ushort[]> groups, IReadOnlyList<ushort> equipped)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(TaskId);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(gender);
        writer.WriteInt32(0);
        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
        {
            var rows = groups[group];
            var selected = equipped[group] != 0 && rows.Length > 0 && rows[0] == equipped[group] ? 1 : 0;
            // The client sends this byte back unchanged at Confirm for a slot the player did not touch, so under fixed it is the worn
            // piece's own row; a 0 there would save the slot empty.
            if (_pages == GearClosetPagesTestingRule.Fixed)
                selected = FixedRowOf(rows, equipped[group]);
            writer.WriteByte((byte)selected);
            for (var row = 0; row < ClientGearCatalog.RowsPerGroup; row++)
            {
                if (row >= rows.Length)
                {
                    writer.WriteBytes(new byte[8]);
                    continue;
                }
                var (type, stars) = GearStats.ElementOf(rows[row]);
                var element = type is > 0 and <= 5 && stars is > 0 and <= 15;
                writer.WriteUInt16(rows[row]);
                writer.WriteByte(0); // Colour: the default dye
                writer.WriteByte(0); // Not locked (byte 3 ≠ 0 is refused, flag 0x80)
                writer.WriteByte(element ? (byte)100 : (byte)1);
                writer.WriteByte(element ? (byte)(type << 4 | stars) : (byte)0);
                writer.WriteByte(0);
                writer.WriteByte(0); // No per-row flag
            }
        }
        var packet = writer.ToArray();
        // Bytes 16..19, the u32 after the sex byte: the capacity a body part.
        if (GearSlots.Active) GearSlots.WriteCapacity(packet, GearSlots.RosterCapacityAt);
        if (packet.Length != WardrobeWireCodec.RosterPacketLength)
            throw new InvalidOperationException("The closet roster has an invalid wire length.");
        return packet;
    }

    private static GameProtocolResult Equip(GameSessionContext session, Character character, WorldSnapshot world, IGameRepository repository,
        int sequence, byte mode, int target, ReadOnlySpan<byte> selections)
    {
        if (selections.Length != ClientGearCatalog.GroupCount || mode != WardrobeWireCodec.InteractionMode ||
            session.PendingSceneKey != 0 || !IsWardrobe(session, character, world, target) ||
            !session.Wardrobe.TryResolve(session.CharacterId, session.CurrentSceneKey, target, selections, out var gender, out var ids) ||
            gender != character.Gender)
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        var equipped = WardrobeWireCodec.EquipmentInWireOrder(character);
        for (var group = 0; group < ids.Length; group++)
            if (ids[group] != 0 && !(_catalog!.IsWearable(ids[group], (ClientGearCategory)group, character.Gender) &&
                                     (StatusAllowed(ids[group]) || ids[group] == equipped[group])))
                return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        try
        {
            Character? dressed;
            if (TailorGearStore.Active(repository))
            {
                var owned = TailorGearStore.Groups(repository, character, Catalog);
                for (var group = 0; group < ids.Length; group++)
                    if (ids[group] != 0 && !owned[group].Contains(ids[group]))
                        return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
                dressed = TailorGearStore.Wear(repository, CharacterProgressIdentity.Of(character), ids, Catalog);
            }
            else dressed = repository.UpdateCharacterEquipment(session.AccountId, session.CharacterId, ids);
            if (dressed is null)
                return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] closet equipment for character {session.CharacterId} not saved: " +
                $"{exception.Message} (the Wardrobe gets a failure).");
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }
        session.Wardrobe.Clear();
        var gear = GearStats.Sum(ids);
        ConsoleLog.Success($"Game[{session.ConnectionId}] saved closet equipment for character {session.CharacterId}: " +
            $"{string.Join(',', ids)} ({gear}).");
        return GameProtocolResult.Aggregate(WardrobeWireCodec.BuildActionSuccess(sequence, character.Gender),
            WardrobeWireCodec.BuildAppearanceInvalidation());
    }

    /// <summary>The worn pieces the closet lists as worn.</summary>
    private static ushort[] WearableOnly(ushort[] worn, byte gender)
    {
        for (var group = 0; group < worn.Length; group++)
            if (worn[group] != 0 && _catalog?.IsWearable(worn[group], (ClientGearCategory)group, gender) != true)
                worn[group] = 0;
        return worn;
    }

    /// <summary>The Wardrobe's own target check: a placed native Wardrobe template in the character's house scene.</summary>
    internal static bool Portable(GameSessionContext session, WorldSnapshot world, int target) =>
        target == 0 && session.PendingSceneKey == 0 && session.CurrentSceneKey != 0 &&
        world.TryGetScene(session.CurrentSceneKey, out var place) &&
        (TownChat.IsPublicTown(place.Key) || place.Kind is SceneKind.House or SceneKind.Generic or SceneKind.Type3 or SceneKind.Type4);

    private static bool IsWardrobe(GameSessionContext session, Character character, WorldSnapshot world, int target)
    {
        if (Portable(session, world, target)) return true;
        var slot = target & 0x00FFFFFF;
        if ((target & unchecked((int)0xFF000000)) != 0x01000000 || slot >= byte.MaxValue ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return false;
        // testing.tailorGearPreview off: a placed template 3 only (ClickMenu.HouseVariants).
        if (!ClickMenu.HouseVariants)
        {
            if (character.HouseFurniture is { } stock)
                return stock.Any(item => item.Slot == slot && item.TemplateId == 3 && item.Orientation != HouseFurnitureItem.StoredOrientation);
            return scene.Objects.Any(item => item.Slot == slot && item.TemplateId == 3 && item.Orientation != HouseFurnitureItem.StoredOrientation);
        }
        if (character.HouseFurniture is { } furniture)
            return furniture.Any(item => item.Slot == slot && Scenario.RetailHouse.IsWardrobe(item.TemplateId) && item.Orientation != HouseFurnitureItem.StoredOrientation);
        return scene.Objects.Any(item => item.Slot == slot && Scenario.RetailHouse.IsWardrobe(item.TemplateId) && item.Orientation != HouseFurnitureItem.StoredOrientation);
    }
}
