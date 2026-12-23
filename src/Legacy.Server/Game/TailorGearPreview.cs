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
        int Scene, int Target, byte Mode, int Page)
    {
        public HashSet<ushort> Offers { get; } = [];
    }

    private sealed class Session
    {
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
                session.CurrentSceneKey, target, mode, state.NextPage++);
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
        if (command != WeaponShopWireCodec.SearchCommand || kind != 1 || payload.Length != 28)
        {
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, Task));
            return true;
        }

        var part = BinaryPrimitives.ReadUInt32BigEndian(payload[8..]);
        var sex = payload[12];
        var maximumPrice = BinaryPrimitives.ReadUInt32BigEndian(payload[18..]);
        var rows = new List<ushort>(100);
        if (maximumPrice >= Price && (sex == 2 || sex == character.Gender))
        {
            if (part < ClientGearCatalog.GroupCount)
                rows.AddRange(Page(character.Gender, (int)part, panel.Page, PartRows));
            else if (part == ClientGearCatalog.GroupCount)
                for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
                    rows.AddRange(Page(character.Gender, group, panel.Page, AllRowsPerPart));
        }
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
            var ids = owned.SelectMany(group => group).ToHashSet();
            rows.RemoveAll(ids.Contains);
        }
        panel.Offers.UnionWith(rows);
        result = GameProtocolResult.One(BuildSearch(sequence, character, economy.Gold, rows, owned));
        ConsoleLog.Info($"Game[{session.ConnectionId}] TAILOR GEAR SEARCH: page {panel.Page}, part {part}, sex {sex}, " +
            $"max {maximumPrice}, {rows.Count} rows at {Price} gold.");
        return true;
    }

    private static IEnumerable<ushort> Page(byte gender, int group, int page, int size)
    {
        var list = GearCloset.ListOf(gender, (ClientGearCategory)group);
        if (list.Count == 0) return [];
        var pages = (list.Count + size - 1) / size;
        var start = (int)((uint)page % (uint)pages) * size;
        return list.Skip(start).Take(size);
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
