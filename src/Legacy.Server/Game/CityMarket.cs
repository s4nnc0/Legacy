using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Merchant's Purchase and Sell Items rows.</summary>
public static class CityMarket
{
    public const ushort MerchantRole = 3;

    private sealed record IssuedCatalog(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, ushort Task);

    private sealed class MarketSession
    {
        public Dictionary<ushort, IssuedCatalog> Catalogs { get; } = [];
        public int LastSequence { get; set; } = int.MinValue;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, MarketSession> Sessions = new();

    /// <summary>Every town service row this server answers.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result) =>
        TailorGearPreview.TryProcess(session, packet, world, repository, out result) ||
        GearCloset.TryProcess(session, packet, world, repository, out result) ||
        CityBeautician.TryProcess(session, packet, world, repository, out result) ||
        CityPeachNymph.TryProcess(session, packet, world, repository, out result) ||
        CityAntiques.TryProcess(session, packet, world, repository, out result) ||
        CityCourtyard.TryProcess(session, packet, world, out result, repository) ||
        // testing.guild retail: 0C01, 0C13, 0C18 and 0C26 that no menu took are refused (Guild); off.
        Guild.On && Guild.TryRefuse(session, packet, out result) ||
        CampaignRoomPreparation.TryProcess(session, packet, world, repository, weapons, out result) ||
        ArenaProtocol.TryProcess(session, packet, world, repository, out result) ||
        CampaignSpectators.TryRefuse(session, packet, world, repository, out result) ||
        CampaignEntry.TryProcess(session, packet, world, repository, out result) ||
        CampaignCouncilProtocol.TryProcess(session, packet, world, repository, out result) ||
        CampaignRoomProtocol.TryProcess(session, packet, world, repository, out result) ||
        CityClerk.TryProcess(session, packet, world, out result) ||
        BlacksmithServices.TryProcess(session, packet, world, repository, weapons, out result) ||
        HouseForge.TryProcess(session, packet, world, repository, weapons, out result) ||
        HouseLoom.TryProcess(session, packet, world, repository, out result) ||
        HouseLoomDye.TryProcess(session, packet, world, repository, out result) ||
        HouseLoomSew.TryProcess(session, packet, world, repository, out result) ||
        CityCommunalForge.TryProcess(session, packet, world, repository, weapons, out result) ||
        CityCommunalLoom.TryProcess(session, packet, world, repository, out result) ||
        CityBlacksmith.TryProcess(session, packet, world, repository, weapons, out result) ||
        WeaponShop.TryProcess(session, packet, world, repository, weapons, out result) ||
        CityMarketServices.TryProcess(session, packet, world, repository, weapons, out result) ||
        CityMainCommands.TryProcess(session, packet, repository, weapons, out result) ||
        TryProcess(session, packet, world, repository, out result);

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository economies)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Sessions.Remove(session);
            return false;
        }
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task is not (CityMarketCatalog.PurchaseTask or CityMarketCatalog.SellItemsTask))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryCatalog(session, packet, world, repository, economies, task, out result);
        if (opcode != GameOpcode.SceneTaskAction)
            return false;
        var parse = task == CityMarketCatalog.PurchaseTask
            ? CityMarketWireCodec.TryParsePurchase(packet, out var request)
            : CityMarketWireCodec.TryParseSale(packet, out request);
        return TryTrade(session, world, economies, task, parse, request, packet, out result);
    }

    private static bool TryCatalog(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ICharacterEconomyRepository economies, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!IsMerchantMenu(session, world, target, task))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        state.Catalogs[task] = new IssuedCatalog(world, session.AccountId, session.CharacterId, character.CreatedAt,
            session.CurrentSceneKey, target, mode, task);
        if (task == CityMarketCatalog.PurchaseTask)
        {
            if (LoomDyes.Active) result = GameProtocolResult.One(CityMarketWireCodec.BuildCatalog(sequence, economy, LoomDyes.Merchant)); else
            result = GameProtocolResult.One(CityMarketWireCodec.BuildCatalog(sequence, economy, CityMarketCatalog.Merchant));
            if (LoomDyes.Active) ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant 0x{target:X8} purchase catalog: {LoomDyes.Merchant.Count} items with Powdered Dye, Liquid Dye and Concentrated Dye, gold {economy.Gold}, {economy.OccupiedItemTypes} item types held."); else
            ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant 0x{target:X8} purchase catalog: {CityMarketCatalog.Merchant.Count} items, " +
                $"gold {economy.Gold}, {economy.OccupiedItemTypes} item types held.");
        }
        else
        {
            result = GameProtocolResult.One(CityMarketWireCodec.BuildSellCatalog(sequence, economy, SellPriceOf));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant 0x{target:X8} sell catalog: gold {economy.Gold}, " +
                $"{economy.Items.Count(item => SellPriceOf(item.ItemId) is not null)} item types to sell.");
        }
        return true;
    }

    private static bool TryTrade(GameSessionContext session, WorldSnapshot world, ICharacterEconomyRepository economies,
        ushort task, CityMarketWireCodec.PurchaseParse parse, CityMarketWireCodec.PurchaseRequest? request,
        ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || !state.Catalogs.TryGetValue(task, out var catalog) ||
            !ReferenceEquals(catalog.World, world) || catalog.Account != session.AccountId ||
            catalog.Character != session.CharacterId || catalog.Scene != session.CurrentSceneKey ||
            session.PendingSceneKey != 0 || !IsMerchantMenu(session, world, catalog.Target, task))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var current = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (current is null) return false;

        if (parse == CityMarketWireCodec.PurchaseParse.Malformed || request is null ||
            request.Target != catalog.Target || request.Mode != catalog.Mode || sequence <= state.LastSequence)
        {
            result = Answer(session, task, sequence, CityMarketWireCodec.Failure, current.Gold, "malformed, foreign or replayed request");
            return true;
        }
        state.LastSequence = sequence;
        var rows = string.Join(", ", request.Rows.Select(row => $"{row.ItemId}x{row.Quantity}"));
        var unknown = request.Rows.FirstOrDefault(row => !CityMarketCatalog.TryFind(row.ItemId, out _));
        if (unknown.ItemId != 0 || request.Rows.Any(row => row.ItemId == 0))
        {
            result = Answer(session, task, sequence, CityMarketWireCodec.InventoryChanged, current.Gold, $"not traded here: {rows}");
            return true;
        }

        try
        {
            if (task == CityMarketCatalog.PurchaseTask)
            {
                var outcome = economies.PurchaseItems(session.AccountId, session.CharacterId, catalog.CharacterCreatedAt,
                    request.Rows.Select(row => new ItemPurchaseLine(row.ItemId, row.Quantity, Offer(row.ItemId).UnitPrice,
                        ItemStacks.Active ? ItemStacks.MaximumOf(row.ItemId) :
                        CityMarketCatalog.StackMaximumOf(row.ItemId))).ToArray(),
                    // testing.progression retail: the item types of the new House, 30.
                    Legacy.Server.Configuration.ProgressionRules.Retail ? Legacy.Server.Game.Scenario.RetailHouse.ItemTypes : CityMarketCatalog.ItemTypeCapacity);
                var gold = outcome.Economy?.Gold ?? current.Gold;
                result = outcome.Outcome switch
                {
                    ItemPurchaseOutcome.Purchased => Answer(session, task, sequence, 0, gold, $"bought {rows}"),
                    ItemPurchaseOutcome.InsufficientGold => Answer(session, task, sequence, CityMarketWireCodec.InsufficientGold, gold, $"not enough gold for {rows}"),
                    ItemPurchaseOutcome.StackLimit => Answer(session, task, sequence, CityMarketWireCodec.StackLimit, gold, $"stack limit for {rows}"),
                    ItemPurchaseOutcome.InventoryChanged => Answer(session, task, sequence, CityMarketWireCodec.InventoryChanged, gold, $"invalid rows or item-type capacity for {rows}"),
                    _ => Answer(session, task, sequence, CityMarketWireCodec.Failure, gold, "unknown character"),
                };
            }
            else
            {
                var outcome = economies.SellItems(session.AccountId, session.CharacterId, catalog.CharacterCreatedAt,
                    request.Rows.Select(row => new ItemSaleLine(row.ItemId, row.Quantity, Offer(row.ItemId).SellPrice)).ToArray());
                var gold = outcome.Economy?.Gold ?? current.Gold;
                result = outcome.Outcome switch
                {
                    ItemSaleOutcome.Sold => Answer(session, task, sequence, 0, gold, $"sold {rows}"),
                    ItemSaleOutcome.NotEnoughItems => Answer(session, task, sequence, CityMarketWireCodec.NotEnoughItems, gold, $"not enough items for {rows}"),
                    ItemSaleOutcome.InventoryChanged => Answer(session, task, sequence, CityMarketWireCodec.InventoryChanged, gold, $"invalid rows for {rows}"),
                    _ => Answer(session, task, sequence, CityMarketWireCodec.Failure, gold, "unknown character"),
                };
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Merchant task {task} save failed ({exception.GetType().Name}); nothing was traded.");
            result = Answer(session, task, sequence, CityMarketWireCodec.Failure, current.Gold, "save failed");
        }
        return true;
    }

    private static uint? SellPriceOf(ushort itemId) =>
        CityMarketCatalog.TryFind(itemId, out var offer) ? offer.SellPrice : null;

    private static CityMarketCatalog.Offer Offer(ushort itemId) =>
        CityMarketCatalog.TryFind(itemId, out var offer) ? offer : throw new ArgumentOutOfRangeException(nameof(itemId));

    private static bool IsMerchantMenu(GameSessionContext session, WorldSnapshot world, int target, ushort task) =>
        session.PendingSceneKey == 0 && CityNpcMenus.TryGetOpen(session, out var menu) &&
        ReferenceEquals(menu.World, world) && menu.Account == session.AccountId && menu.Character == session.CharacterId &&
        menu.Scene == session.CurrentSceneKey && menu.EntityId == target && menu.Rows.Contains(task) &&
        CityNpcRoster.TryFind(menu.Scene, target, out var npc) && npc.RoleCode == MerchantRole;

    private static GameProtocolResult Answer(GameSessionContext session, ushort task, int sequence, int code, long gold, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant task {task} request {sequence}: result 0x{code:X8}, gold {gold} ({reason}).");
        return GameProtocolResult.One(task == CityMarketCatalog.PurchaseTask
            ? CityMarketWireCodec.BuildPurchaseResult(sequence, code, gold)
            : CityMarketWireCodec.BuildSaleResult(sequence, code, task));
    }
}
