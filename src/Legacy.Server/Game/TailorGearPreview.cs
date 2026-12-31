using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Native Broker Gear (129) at the Tailor.</summary>
public static class TailorGearPreview
{
    private const ushort Task = CityMarketWindowWireCodec.BrokerGearTask;
    public const uint Price = 1_000_000; // Total, including the client's minimum fee of 1
    private const uint ListingPrice = Price - 1;
    private const int AllRowsPerPart = 20; // Native search decoder has room for 100 rows, not 5 x 90
    private const int PartRows = ClientGearCatalog.RowsPerGroup - 1;
    private const int Header = 15;

    public static bool Enabled { get; private set; }
    public static void Use(bool enabled) => Enabled = enabled;

    private sealed record Panel(WorldSnapshot World, int Account, int Character, DateTimeOffset CreatedAt,
        int Scene, int Target, byte Mode, int Page, int Order)
    {
        public HashSet<ushort> Offers { get; } = [];
    }

    private sealed class Session
    {
        /// <summary>The order the session's panels walk page by page, so every piece comes up before one repeats.</summary>
        public readonly int Order = Random.Shared.Next();
        public int NextPage;
        public Panel? Open;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Session> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Enabled || packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository economies)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            if (Sessions.TryGetValue(session, out var previous)) previous.Open = null;
            return false;
        }
        if (packet.Length < 13 || opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != Task)
            return false;

        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var mode = packet[8];
        if (!CityMarketServices.IsOpenRow(session, world, target, Task, CityMarketServices.TailorRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null || character.Gender > 1)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
        {
            state.Open = new Panel(world, session.AccountId, session.CharacterId, character.CreatedAt,
                session.CurrentSceneKey, target, mode, state.NextPage++, state.Order);
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildBrokerSearch(sequence, Task, economy.Gold));
            ConsoleLog.Info($"Game[{session.ConnectionId}] TAILOR GEAR OPEN: page {state.Open.Page}, mode {mode}, target 0x{target:X8}.");
            return true;
        }
        if (opcode != GameOpcode.SceneTaskAction)
            return false;

        var panel = state.Open;
        if (panel is null || !ReferenceEquals(panel.World, world) ||
            panel.Account != session.AccountId || panel.Character != session.CharacterId ||
            panel.CreatedAt != character.CreatedAt || panel.Scene != session.CurrentSceneKey ||
            panel.Target != target || panel.Mode != mode || session.PendingSceneKey != 0)
        {
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, Task));
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] TAILOR GEAR ACTION: {Convert.ToHexString(packet[..Math.Min(packet.Length, 160)])}");
        if (packet.Length < Header + 8 || BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != packet.Length - Header)
        {
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, Task));
            return true;
        }
        var payload = packet[Header..];
        var command = BinaryPrimitives.ReadUInt32BigEndian(payload);
        var kind = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
        if (command == WeaponShopWireCodec.PurchaseCommand && kind == 1)
        {
            var id = payload.Length >= 14 ? BinaryPrimitives.ReadUInt16BigEndian(payload[12..]) : (ushort)0;
            var code = WeaponShopWireCodec.InventoryChanged;
            var gold = economy.Gold;
            var reason = "invalid, stale or already purchased listing";
            if (payload.Length == WeaponShopWireCodec.PurchasePayloadLength &&
                BinaryPrimitives.ReadUInt32BigEndian(payload[8..]) == 0x10000u + id &&
                payload[14] == 1 && panel.Offers.Contains(id))
            {
                if (BinaryPrimitives.ReadUInt32BigEndian(payload[15..]) != ListingPrice ||
                    BinaryPrimitives.ReadUInt16BigEndian(payload[19..]) != 0)
                {
                    code = WeaponShopWireCodec.PriceChanged;
                    reason = "price or fee changed";
                }
                else if (!TailorGearStore.Active(repository))
                {
                    code = WeaponShopWireCodec.DataAccessError;
                    reason = "purchase unsupported by storage or progression mode";
                }
                else
                {
                    try
                    {
                        var bought = TailorGearStore.Buy(repository, CharacterProgressIdentity.Of(character), id, GearCloset.Catalog);
                        gold = bought.Economy?.Gold ?? gold;
                        reason = bought.Status.ToString();
                        code = bought.Status switch
                        {
                            TailorGearStore.Outcome.Bought => 0,
                            TailorGearStore.Outcome.AlreadyOwned => WeaponShopWireCodec.InventoryChanged,
                            TailorGearStore.Outcome.Full => WeaponShopWireCodec.ArmoryFull,
                            TailorGearStore.Outcome.InsufficientGold => WeaponShopWireCodec.InsufficientGold,
                            _ => WeaponShopWireCodec.DataAccessError,
                        };
                        if (code == 0 || bought.Status == TailorGearStore.Outcome.AlreadyOwned)
                            panel.Offers.Remove(id);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
                    {
                        code = WeaponShopWireCodec.DataAccessError;
                        reason = $"storage error ({ex.GetType().Name})";
                    }
                }
            }
            result = GameProtocolResult.One(BuildPurchaseResult(sequence, code, id, gold));
            ConsoleLog.Info($"Game[{session.ConnectionId}] TAILOR GEAR PURCHASE: id {id}, result 0x{code:X8}, gold {gold}, {reason}.");
            return true;
        }
        if (command != WeaponShopWireCodec.SearchCommand || kind != 1 || !SearchIds(payload, out var matches))
        {
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, Task));
            return true;
        }

        var part = BinaryPrimitives.ReadUInt32BigEndian(payload[8..]);
        var sex = payload[12];
        var maximumPrice = BinaryPrimitives.ReadUInt32BigEndian(payload[18..]);
        var rows = new List<ushort>(100);
        panel.Offers.Clear();
        ushort[][]? owned = null;
        if (TailorGearStore.Active(repository))
        {
            try
            {
                owned = TailorGearStore.Groups(repository, character, GearCloset.Catalog);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
            {
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Tailor owned gear not read: {ex.GetType().Name}.");
                result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, Task));
                return true;
            }
        }
        if (maximumPrice >= Price && (sex == 2 || sex == character.Gender))
        {
            var ids = owned?.SelectMany(group => group).ToHashSet() ?? new HashSet<ushort>();
            if (part < ClientGearCatalog.GroupCount)
                rows.AddRange(Draw(panel, character.Gender, (int)part, ids, PartRows, matches));
            else if (part == ClientGearCatalog.GroupCount)
                for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
                    rows.AddRange(Draw(panel, character.Gender, group, ids, AllRowsPerPart, matches));
        }
        panel.Offers.UnionWith(rows);
        result = GameProtocolResult.One(BuildSearch(sequence, character, economy.Gold, rows, owned));
        ConsoleLog.Info($"Game[{session.ConnectionId}] TAILOR GEAR SEARCH: page {panel.Page}, part {part}, sex {sex}, " +
            $"max {maximumPrice}, {rows.Count} rows at {Price} gold.");
        return true;
    }

    private static readonly HashSet<ushort> BestGear = [
        416, 768, 960, 1024, 1248, 1280, 1344, 1376, 1632, 1664, 1760, 2208, 2240, 2304, 2336, 2592, 2656, 2720, 2816, 2848,
        2880, 2881, 2882, 2883, 2884, 2885, 2886, 2920, 2952, 3029, 3030, 3041, 3042, 3064, 3065, 3066, 3067, 3068, 3069, 3070,
        3071, 3072, 3073, 3074, 3075, 3084, 3085, 3102, 3103, 3114, 3115, 3140, 3141, 3144, 3145, 3569, 3570, 3589, 3590, 3706,
        3707, 4040, 4051, 4061, 4071, 4259, 4269, 4279, 4289, 4392, 4393, 4818, 4829, 4840, 4851, 4883, 4927, 4928, 4937, 4938,
        4940, 4958, 4959, 4960, 4961, 4962, 4963, 5107, 5117, 5127, 5137, 5230, 5593, 5604, 5615, 5634, 5663, 5664, 5669, 5670,
        5789, 5800, 5859, 5860, 5861, 5862, 5873, 5874, 5877, 5878, 5899, 5904, 5905, 5988, 5999, 6097, 6153, 6164, 6219, 6220,
        6241, 6242, 6243, 6244, 6245, 6246, 6247, 6248, 6330, 6341, 6342, 6343, 6456, 6457, 6478, 6489, 6582, 6583, 6588, 6589,
        6597, 6598, 6601, 6602, 6605, 6612, 6613, 6636, 6637, 6642, 6643, 6682, 6683, 6684, 6685, 6686, 6687, 6710, 6711, 6714,
        6715, 6716, 6717, 6724, 6725, 6728, 6729, 6730, 6731, 6744, 6745, 6746, 6747, 6750, 6751, 6752, 6844, 6845, 6856, 6857,
        6860, 6861, 6870, 6871, 6882, 6883, 6886, 6887, 6912, 6913, 6934, 6935, 6940, 6941, 6950, 6951, 7016, 7017, 7024, 7025,
        7026, 7028, 7029, 7030, 7031, 7032, 7033, 7034, 7035, 7036, 7037, 7038, 7039, 7040, 7041, 7044, 7045, 7046, 7047, 7048,
        7049, 7050, 7051, 7052, 7053, 7054, 7055, 7056, 7057, 7060, 7061, 7062, 7063, 7064, 7065, 7066, 7067, 7068, 7069, 7070,
        7071, 7072, 7073, 7074, 7075, 7076, 7077, 7078, 7080, 7081, 7084, 7085, 7086, 7087, 7088, 7089, 7090, 7091, 7093, 7130,
        7131, 7132, 7133, 7163, 7222, 7223, 7230, 7231, 7240, 7241, 7244, 7245, 7246, 7247, 7278, 7279, 7280, 7281, 7286, 7287,
        7328, 7329, 7334, 7335, 7340, 7341, 7344, 7345, 7354, 7355, 7356, 7357, 7504, 7505, 7516, 7517, 7530, 7531, 7560, 7561,
        7572, 7573, 7610, 7611, 7616, 7617, 7622, 7623, 7654, 7655, 7696, 7720, 7721, 7730, 7731, 7732, 7733, 7748, 7749, 7752,
        7753, 7778, 7779, 7786, 7787, 7794, 7795, 7842, 7843, 7848, 7849, 7874, 7875, 7880, 7881, 7900, 7901, 7904, 7905, 7916,
        7917, 7922, 7923, 7924, 7925, 7930, 7931, 7935, 7938, 7939, 7954, 7955, 7960, 7961, 7962, 7963, 7980, 7981, 7990, 7991,
        7994, 7995, 8004, 8005, 8020, 8021, 8022, 8023, 8032, 8038, 8039, 8044, 8045, 8050, 8051, 8057, 8058, 8059, 8068, 8069,
        8074, 8075, 8084, 8085, 8098, 8099, 8197, 8200, 8201, 8218, 8219, 8224, 8230, 8231, 8244, 8245, 8246, 8247, 8248, 8249,
        8258, 8259, 8264, 8265, 8266, 8267, 8284, 8285, 8288, 8289, 8296, 8297, 8298, 8299, 8304, 8305, 8306, 8307, 8308, 8309,
        8312, 8313, 8314, 8315, 8316, 8317, 8320, 8321, 8322, 8323, 8328, 8329, 8330, 8331, 8332, 8333, 8336, 8337, 8338, 8339,
        8342, 8343, 8346, 8347, 8348, 8349, 8350, 8351, 8352, 8353, 8356, 8357, 8360, 8361, 8362, 8363, 8364, 8365, 8368, 8369,
        8370, 8371, 8372, 8373, 8374, 8375, 8376, 8377, 8380, 8381, 8382, 8383, 8384, 8385, 8386, 8387, 8390, 8391, 8392, 8393,
        8394, 8395, 8396, 8397, 8400, 8401, 8402, 8403, 8406, 8407, 8412, 8413, 8414, 8415, 8416, 8417, 8422, 8423, 8424, 8425,
        8428, 8429, 8430, 8431, 8432, 8433, 8436, 8437, 8438, 8439, 8442, 8443, 8444, 8445, 8446, 8447, 8448, 8449, 8450, 8451,
        8452, 8453, 8454, 8455, 8456, 8457, 10319, 10415, 10447, 10479, 10511, 10767, 10799, 11023, 11055, 11343, 11407, 11439, 11471, 11503,
        11791, 11823, 11919, 11983, 12015, 12048, 12049, 12050, 12051, 12052, 12053, 12087, 12119, 12208, 12209, 12375, 12377, 12394, 12395, 12396,
        12397, 12466, 12467, 12468, 12469, 12470, 12471, 12472, 12473, 12474, 12475, 12476, 12477, 12648, 12649, 12656, 12657, 12754, 12755, 12874,
        12927, 12928, 12967, 12968, 13055, 13056, 13075, 13076, 13118, 13119, 13523, 13534, 13544, 13554, 13742, 13752, 13762, 13772, 13805, 13806,
        14322, 14333, 14344, 14355, 14362, 14363, 14369, 14374, 14375, 14394, 14395, 14396, 14397, 14398, 14399, 14539, 14549, 14559, 14569, 14660,
        14661, 14662, 14663, 14841, 14869, 14870, 14888, 15226, 15237, 15436, 15447, 15494, 15495, 15520, 15521, 15522, 15523, 15534, 15535, 15538,
        15539, 15740, 15745, 15746, 15829, 15840, 15977, 16169, 16180, 16191, 16202, 16237, 16238, 16239, 16240, 16259, 16260, 16261, 16262, 16263,
        16264, 16265, 16266, 16349, 16429, 16469, 16480, 16491, 16502, 16513, 16524, 16633, 16634, 16635, 16636, 16637, 16638, 16639, 16640, 16643,
        16644, 16655, 16656, 16657, 16658, 16659, 16673, 16684, 16767, 16768, 16790, 16791, 16792, 16793, 16794, 16795, 16801, 16802, 16803, 16804,
        16821, 16822, 16827, 16828, 16833, 16834, 16835, 16836, 16855, 16869, 16870, 16871, 16872, 16873, 16874, 16899, 16900, 16901, 16902, 16909,
        16910, 16917, 16918, 16927, 16928, 16932, 16933, 16934, 17025, 17026, 17035, 17036, 17039, 17040, 17051, 17052, 17063, 17064, 17067, 17068,
        17093, 17094, 17115, 17116, 17193, 17194, 17199, 17200, 17201, 17202, 17204, 17205, 17206, 17207, 17208, 17209, 17210, 17211, 17212, 17215,
        17217, 17218, 17219, 17220, 17222, 17223, 17224, 17226, 17229, 17230, 17231, 17232, 17233, 17235, 17236, 17239, 17240, 17241, 17243, 17277,
        17278, 17287, 17288, 17293, 17294, 17307, 17308, 17320, 17379, 17380, 17385, 17386, 17387, 17388, 17402, 17433, 17434, 17437, 17438, 17439,
        17440, 17481, 17482, 17489, 17490, 17495, 17496, 17499, 17500, 17505, 17506, 17511, 17512, 17673, 17674, 17685, 17686, 17779, 17780, 17811,
        17812, 17835, 17845, 17846, 17905, 17906, 17909, 17910, 17935, 17936, 17951, 17952, 17999, 18000, 18005, 18006, 18013, 18014, 18031, 18032,
        18033, 18034, 18037, 18038, 18057, 18058, 18061, 18062, 18073, 18074, 18079, 18080, 18081, 18082, 18085, 18086, 18087, 18088, 18092, 18095,
        18096, 18099, 18100, 18119, 18120, 18161, 18162, 18177, 18178, 18189, 18201, 18202, 18207, 18208, 18210, 18219, 18220, 18231, 18232, 18255,
        18256, 18354, 18357, 18358, 18359, 18360, 18361, 18362, 18365, 18366, 18369, 18370, 18375, 18376, 18379, 18380, 18381, 18385, 18386, 18387,
        18388, 18401, 18402, 18403, 18404, 18405, 18406, 18415, 18416, 18417, 18418, 18421, 18422, 18423, 18424, 18441, 18442, 18445, 18446, 18447,
        18448, 18451, 18452, 18453, 18454, 18455, 18456, 18457, 18458, 18461, 18462, 18463, 18464, 18465, 18466, 18469, 18470, 18471, 18472, 18473,
        18474, 18477, 18478, 18479, 18480, 18481, 18482, 18485, 18486, 18487, 18488, 18489, 18490, 18493, 18494, 18495, 18496, 18499, 18500, 18503,
        18504, 18505, 18506, 18507, 18508, 18509, 18510, 18513, 18514, 18517, 18518, 18519, 18520, 18521, 18522, 18525, 18526, 18527, 18528, 18529,
        18530, 18531, 18532, 18533, 18534, 18537, 18538, 18539, 18540, 18541, 18542, 18543, 18544, 18547, 18548, 18549, 18550, 18551, 18552, 18553,
        18554, 18557, 18558, 18559, 18560, 18563, 18564, 18565, 18566, 18569, 18570, 18571, 18572, 18573, 18574, 18577, 18578, 18579, 18580, 18581,
        18582, 18585, 18586, 18587, 18588, 18589, 18590, 18593, 18594, 18595, 18596, 18599, 18600, 18601, 18602, 18603, 18604, 18605, 18606, 18607,
        18608, 18609, 18610, 18611, 18612, 18613, 18614, 20512, 20513, 20514, 20515, 20556, 20558, 20624, 20625, 20626, 20627, 20628, 20629, 20630,
        20631, 20632, 20633, 20634, 20635, 20656, 20657, 20664, 20665, 20676, 20677, 20864, 20865, 20880, 20881, 20910, 20911, 21320, 21331, 21341,
        21351, 21529, 21539, 21549, 21559, 21576, 21577, 22064, 22075, 22086, 22097, 22103, 22104, 22126, 22127, 22128, 22129, 22130, 22131, 22263,
        22273, 22283, 22293, 22734, 22745, 22763, 22764, 22765, 22791, 22792, 22797, 22798, 22839, 22850, 22903, 22904, 22905, 22906, 22917, 22918,
        22921, 22922, 22939, 22944, 22945, 23028, 23039, 23168, 23179, 23234, 23235, 23238, 23239, 23258, 23259, 23260, 23261, 23262, 23263, 23264,
        23265, 23266, 23306, 23317, 23350, 23361, 23362, 23363, 23472, 23473, 23476, 23477, 23487, 23500, 23511, 23557, 23598, 23599, 23610, 23618,
        23642, 23643, 23648, 23649, 23682, 23683, 23684, 23685, 23686, 23687, 23708, 23709, 23712, 23713, 23714, 23715, 23722, 23723, 23726, 23727,
        23730, 23731, 23740, 23741, 23748, 23749, 23844, 23845, 23852, 23853, 23856, 23857, 23866, 23867, 23878, 23879, 23882, 23883, 23908, 23909,
        23912, 23913, 23924, 23925, 23946, 23947, 24008, 24009, 24010, 24011, 24013, 24014, 24015, 24048, 24049, 24058, 24059, 24060, 24061, 24078,
        24079, 24091, 24150, 24151, 24158, 24159, 24202, 24203, 24204, 24205, 24254, 24255, 24260, 24261, 24264, 24265, 24270, 24271, 24280, 24281,
        24282, 24283, 24444, 24445, 24458, 24459, 24488, 24489, 24500, 24501, 24544, 24545, 24546, 24547, 24558, 24559, 24582, 24583, 24594, 24595,
        24624, 24650, 24651, 24658, 24659, 24662, 24663, 24676, 24677, 24680, 24681, 24692, 24693, 24704, 24705, 24714, 24715, 24722, 24723, 24762,
        24763, 24770, 24771, 24776, 24777, 24802, 24803, 24808, 24809, 24828, 24829, 24832, 24833, 24844, 24845, 24852, 24853, 24858, 24859, 24863,
        24866, 24867, 24880, 24881, 24888, 24889, 24890, 24891, 24900, 24901, 24906, 24907, 24908, 24909, 24914, 24915, 24922, 24923, 24926, 24927,
        24932, 24933, 24942, 24943, 24948, 24949, 24950, 24951, 24960, 24961, 24966, 24967, 24972, 24973, 24978, 24979, 24981, 24986, 24987, 24996,
        24997, 25002, 25003, 25004, 25005, 25014, 25015, 25016, 25017, 25024, 25025, 25125, 25128, 25129, 25136, 25137, 25146, 25147, 25150, 25151,
        25152, 25158, 25159, 25174, 25175, 25176, 25177, 25186, 25187, 25192, 25193, 25194, 25195, 25212, 25213, 25216, 25217, 25224, 25225, 25226,
        25227, 25232, 25233, 25234, 25235, 25236, 25237, 25242, 25243, 25244, 25245, 25248, 25249, 25256, 25257, 25258, 25259, 25260, 25261, 25264,
        25265, 25266, 25267, 25270, 25271, 25274, 25275, 25276, 25277, 25278, 25279, 25280, 25281, 25288, 25289, 25290, 25291, 25292, 25293, 25296,
        25297, 25298, 25299, 25300, 25301, 25304, 25305, 25310, 25311, 25312, 25313, 25318, 25319, 25320, 25321, 25322, 25323, 25324, 25325, 25328,
        25329, 25340, 25341, 25342, 25343, 25344, 25345, 25350, 25351, 25352, 25356, 25357, 25358, 25359, 25360, 25361, 25364, 25365, 25366, 25367,
        25370, 25371, 25372, 25373, 25374, 25375, 25376, 25377, 25378, 25379, 25380, 25381, 25382, 25383, 25384, 25385, 30512, 30513, 30514, 30515,
        30552, 30554, 30556, 30557, 30558, 30559, 30624, 30625, 30626, 30627, 30628, 30629, 30630, 30631, 30632, 30633, 30634, 30635, 30656, 30657,
        30660, 30661, 30932, 30933, 30948, 30949, 31050, 31051, 31384, 31395, 31405, 31415, 31595, 31605, 31615, 31625, 31719, 31720, 31949, 32134,
        32145, 32156, 32167, 32249, 32250, 32278, 32279, 32280, 32281, 32282, 32283, 32416, 32426, 32436, 32446, 32537, 32886, 32897, 32942, 32943,
        32948, 32949, 33056, 33057, 33058, 33059, 33070, 33071, 33074, 33075, 33098, 33103, 33104, 33187, 33198, 33249, 33250, 33330, 33341, 33394,
        33395, 33396, 33397, 33414, 33415, 33416, 33417, 33418, 33419, 33420, 33421, 33425, 33426, 33427, 33465, 33476, 33509, 33520, 33521, 33522,
        33633, 33634, 33657, 33668, 33755, 33756, 33767, 33768, 33769, 33770, 33793, 33794, 33799, 33800, 33833, 33834, 33835, 33836, 33837, 33838,
        33859, 33860, 33863, 33864, 33865, 33866, 33873, 33874, 33877, 33878, 33881, 33882, 33891, 33892, 33895, 33896, 33898, 33989, 33990, 33993,
        33994, 34001, 34002, 34005, 34006, 34027, 34028, 34031, 34032, 34057, 34058, 34069, 34085, 34086, 34089, 34090, 34095, 34096, 34101, 34102,
        34157, 34158, 34159, 34160, 34163, 34164, 34166, 34205, 34206, 34213, 34214, 34215, 34216, 34246, 34305, 34306, 34313, 34314, 34357, 34358,
        34359, 34360, 34363, 34364, 34405, 34406, 34413, 34414, 34417, 34418, 34423, 34424, 34433, 34434, 34435, 34436, 34597, 34598, 34611, 34612,
        34627, 34628, 34643, 34644, 34655, 34656, 34657, 34658, 34675, 34676, 34693, 34694, 34701, 34702, 34713, 34714, 34737, 34738, 34779, 34787,
        34788, 34795, 34796, 34805, 34806, 34813, 34814, 34817, 34818, 34831, 34832, 34835, 34836, 34841, 34842, 34847, 34848, 34861, 34862, 34869,
        34870, 34877, 34878, 34891, 34892, 34911, 34912, 34917, 34918, 34921, 34922, 34957, 34958, 34963, 34964, 34979, 34980, 34983, 34984, 34987,
        34988, 34999, 35000, 35005, 35006, 35007, 35008, 35013, 35014, 35018, 35021, 35022, 35023, 35024, 35035, 35036, 35043, 35044, 35045, 35046,
        35055, 35056, 35061, 35062, 35063, 35064, 35069, 35070, 35077, 35078, 35081, 35082, 35087, 35088, 35097, 35098, 35103, 35104, 35105, 35106,
        35115, 35116, 35121, 35122, 35127, 35128, 35133, 35134, 35140, 35141, 35142, 35151, 35152, 35157, 35158, 35159, 35160, 35169, 35170, 35175,
        35176, 35181, 35182, 35279, 35280, 35283, 35284, 35293, 35294, 35301, 35302, 35307, 35313, 35314, 35329, 35330, 35331, 35332, 35341, 35342,
        35349, 35350, 35367, 35368, 35371, 35372, 35379, 35380, 35381, 35382, 35387, 35388, 35389, 35390, 35397, 35398, 35399, 35400, 35403, 35404,
        35411, 35412, 35413, 35414, 35415, 35416, 35419, 35420, 35421, 35422, 35425, 35426, 35431, 35432, 35433, 35434, 35435, 35436, 35443, 35444,
        35445, 35446, 35447, 35448, 35453, 35454, 35459, 35460, 35465, 35466, 35467, 35468, 35473, 35474, 35475, 35476, 35477, 35478, 35479, 35480,
        35499, 35500, 35505, 35506, 35507, 35511, 35512, 35513, 35514, 35515, 35516, 35519, 35520, 35521, 35522, 35525, 35526, 35528, 35529, 35530,
        35531, 35532, 35533, 35534, 35535, 35536, 35537, 35538, 35539, 35540, 40001, 40002, 40003, 40004, 40005, 40011, 40012, 40013, 40014, 40015,
        40016, 40017, 40018, 40019, 40020, 40031, 40032, 40033, 40035, 40036, 40037, 40041, 40042, 40043, 40050, 40051, 40052, 40053, 40057, 40058,
        40059, 40063, 40064, 40065, 40066, 40067, 40068, 40069, 40070, 40071, 40072, 40073, 40074, 40075, 40076, 40077, 40078, 40079, 40080, 40081,
        40082, 40083, 40084, 40085, 40086, 40087, 40105, 40106, 40109, 40110, 40115, 40116, 40117, 40118, 40119, 40120, 40121, 40122, 40123, 40124,
        40125, 40126, 40127, 40128, 40129, 40130, 40131, 40132, 40133, 40134, 40135, 40136, 40137, 40138, 40142, 40143, 40145, 40146, 40151, 40152,
        40153, 40154, 40155, 40156, 40157, 40158, 40159, 40160, 40161, 40162, 40163, 40164, 40165, 40169, 40170, 40171, 40172, 40173, 40174, 40175,
        40176, 40177, 40178, 40179, 40180, 40181, 40182, 40183, 40184, 40185, 40186, 40187, 40188, 40189, 40190, 40191, 40192, 40193, 40194, 40197,
        40206, 40207, 40208, 40209, 40212, 40213, 40230, 40231, 40232, 40233, 40234, 40235, 40236, 40237, 40238, 40239, 40240, 40241, 40242, 40243,
        40245, 40246, 40247, 40248, 40249, 40250, 40251, 40252, 40253, 40254, 40255, 40256, 40257, 40258, 40259, 40260, 40272, 40273, 40274, 40275,
        40276, 40277, 40278, 40279, 40280, 40281, 40282, 40283, 40284, 40285, 40286, 40287, 40288, 40289, 40290, 40291, 40292, 40293, 40294, 40295,
        40296, 40297, 40298, 40299, 40300, 40301, 40302, 40303, 40304, 40305, 40344, 40345, 40346, 40347, 40348, 40349, 40350, 40352, 40353, 40354,
        40355, 40356, 40357, 40358, 40366, 40367, 40368, 40369, 40370, 40371, 40372, 40373, 40374, 40375, 40380, 40390, 40391, 40392, 40393, 40394,
        40395, 40396, 40397, 40398, 40399, 40400, 40401, 40402, 40404, 40405, 40406, 40407, 40408, 40409, 40410, 40411, 40412, 40413, 40414, 40415,
        40416, 40417, 40418, 40419, 40420, 40425, 40426, 40427, 40428, 40429, 40430, 40431, 40432, 40433, 40434, 40437, 40438, 40439, 40440, 40465,
        40466, 40467, 40468, 40469, 40470, 40471, 40472, 40473, 40474, 40490, 40491, 40492, 40493, 40501, 40502, 40503, 40506, 40507, 40508, 40509,
        40510, 40511, 40512, 40513, 40514, 40515, 40516, 40517, 40518, 40519, 40520, 40524, 40525, 40526, 40527, 40532, 40533, 40534, 40535, 40536,
        40537, 40538, 40539, 40540, 40541, 40542, 40543, 40544, 40545, 40546, 40547, 40548, 40549
    ];

    // Fold every matching level to its best representative before sampling the page.
    private static readonly byte[] Winners = LoadWinners();
    private static byte[] LoadWinners()
    {
        var packed = Convert.FromBase64String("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");
        using var stream = new System.IO.Compression.GZipStream(new MemoryStream(packed), System.IO.Compression.CompressionMode.Decompress);
        var map = new byte[131072];
        stream.ReadExactly(map);
        return map;
    }

    private static bool SearchIds(ReadOnlySpan<byte> payload, out HashSet<ushort>? matches)
    {
        matches = null;
        if (payload.Length < 28) return false;
        var count = BinaryPrimitives.ReadUInt16BigEndian(payload[26..]);
        if (count == ushort.MaxValue) return payload.Length == 28;
        if (count > 500 || payload.Length != 28 + count * 2) return false;
        matches = [];
        for (var n = 0; n < count; n++)
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(payload[(28 + n * 2)..]);
            // The winners are rows of the expanded table.
            var winner = GearCloset.Catalog.HasZGear ? BinaryPrimitives.ReadUInt16LittleEndian(Winners.AsSpan(id * 2)) : id;
            if (winner != 0) matches.Add(winner);
        }
        return true;
    }

    /// <summary>The panel's page of the part's pieces in its order.</summary>
    private static IEnumerable<ushort> Draw(Panel panel, byte gender, int group, HashSet<ushort> owned, int size, HashSet<ushort>? matches)
    {
        var all = GearCloset.ListOf(gender, (ClientGearCategory)group).Distinct().ToArray();
        new Random(unchecked(panel.Order + group)).Shuffle(all);
        var pool = all.Where(id => !owned.Contains(id) && (!GearCloset.Catalog.HasZGear || BestGear.Contains(id)) && (matches is null || matches.Contains(id))).ToArray();
        if (pool.Length <= size) return pool;
        var pages = (pool.Length + size - 1) / size;
        return pool.Skip((int)((uint)panel.Page % (uint)pages) * size).Take(size);
    }

    internal static byte[] BuildSearch(int sequence, Character character, long gold, IReadOnlyList<ushort> rows, ushort[][]? owned = null)
    {
        if (rows.Count > 100)
            throw new ArgumentOutOfRangeException(nameof(rows));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(Task);
        writer.WriteByte(0); // Empty preview name (C string)
        writer.WriteUInt16(0);
        writer.WriteByte(character.Gender);
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        foreach (var id in worn) writer.WriteUInt16(id);
        writer.WriteUInt32(WireGold(gold));
        writer.WriteUInt16(0); // Zero fee rate; the client still adds a minimum fee of 1
        writer.WriteByte((byte)rows.Count);
        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
        {
            // Native display expects owned count first, then capacity.
            writer.WriteUInt16((ushort)(owned is null ? (worn[group] == 0 ? 0 : 1) : owned[group].Length));
            writer.WriteUInt16((ushort)GearSlots.Capacity);
        }
        Span<byte> record = stackalloc byte[LoomWireCodec.RecordLength];
        foreach (var id in rows)
        {
            var gear = GearCrafts.RecordOf(id, null);
            writer.WriteByte((byte)(id / 10_000));
            writer.WriteUInt32(0x10000u + id); // Unique listing id
            gear.Write(record);
            writer.WriteBytes(record);
            writer.WriteByte(0);
            writer.WriteUInt32(ListingPrice);
            writer.WriteUInt32(0);
        }
        return writer.ToArray();
    }

    private static byte[] BuildPurchaseResult(int sequence, int code, ushort id, long gold)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(WeaponShopWireCodec.PurchaseResultOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(code);
        writer.WriteUInt32(1);
        writer.WriteUInt16(id);
        writer.WriteByte(1);
        writer.WriteUInt32(WireGold(gold));
        return writer.ToArray();
    }

    private static uint WireGold(long gold) => (uint)Math.Clamp(gold, 0, CharacterEconomy.MaximumGold);
}
