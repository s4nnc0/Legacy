using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Antiques Dealer's Purchase ▸ Items and Purchase ▸ Gems rows.</summary>
public static class CityAntiques
{
    private sealed record IssuedCatalog(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, ushort Task);

    private sealed class AntiquesSession
    {
        public Dictionary<ushort, IssuedCatalog> Catalogs { get; } = [];
        public int LastSequence { get; set; } = int.MinValue;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, AntiquesSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        if (CityFurniture.TryProcess(session, packet, world, repository, out result))
            return true;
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
        if (CityAntiquesCatalog.StockOf(task) is not { } stock)
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryCatalog(session, packet, world, repository, economies, task, stock, out result);
        if (opcode != GameOpcode.SceneTaskAction)
            return false;
        var parse = CityMarketWireCodec.TryParseRows(packet, task, out var request);
        return TryPurchase(session, world, economies, task, parse, request, packet, out result);
    }

    private static bool TryCatalog(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ICharacterEconomyRepository economies, ushort task,
        IReadOnlyList<CityAntiquesCatalog.Offer> stock, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, task, CityAntiquesCatalog.AntiquesDealerRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        state.Catalogs[task] = new IssuedCatalog(world, session.AccountId, session.CharacterId, character.CreatedAt,
            session.CurrentSceneKey, target, mode, task);
        result = GameProtocolResult.One(CityAntiquesWireCodec.BuildCatalog(sequence, task, economy, stock));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Antiques Dealer 0x{target:X8} task {task} catalog: {stock.Count} items, " +
            $"Legacy Points {economy.LegacyPoints}, {economy.OccupiedItemTypes} item types held.");
        return true;
    }

    private static bool TryPurchase(GameSessionContext session, WorldSnapshot world, ICharacterEconomyRepository economies,
        ushort task, CityMarketWireCodec.PurchaseParse parse, CityMarketWireCodec.PurchaseRequest? request,
        ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || !state.Catalogs.TryGetValue(task, out var catalog) ||
            !ReferenceEquals(catalog.World, world) || catalog.Account != session.AccountId ||
            catalog.Character != session.CharacterId || catalog.Scene != session.CurrentSceneKey ||
            session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, catalog.Target, task, CityAntiquesCatalog.AntiquesDealerRole))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var current = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (current is null) return false;

        if (parse == CityMarketWireCodec.PurchaseParse.Malformed || request is null ||
            request.Target != catalog.Target || request.Mode != catalog.Mode || sequence <= state.LastSequence)
        {
            result = Answer(session, task, sequence, CityAntiquesWireCodec.Failure, current.LegacyPoints, "malformed, foreign or replayed request");
            return true;
        }
        state.LastSequence = sequence;
        var rows = string.Join(", ", request.Rows.Select(row => $"{row.ItemId}x{row.Quantity}"));
        if (request.Rows.Any(row => !CityAntiquesCatalog.TryFind(task, row.ItemId, out _)))
        {
            result = Answer(session, task, sequence, CityAntiquesWireCodec.InventoryChanged, current.LegacyPoints, $"not sold here: {rows}");
            return true;
        }

        try
        {
            var outcome = economies.PurchaseItemsWithLegacyPoints(session.AccountId, session.CharacterId, catalog.CharacterCreatedAt,
                request.Rows.Select(row => new ItemPurchaseLine(row.ItemId, row.Quantity, Offer(task, row.ItemId).Price,
                    ItemStacks.Active ? ItemStacks.MaximumOf(row.ItemId) :
                    CityAntiquesCatalog.StackMaximumOf(row.ItemId))).ToArray(),
                // testing.progression retail: the item types of the new House, 30.
                Legacy.Server.Configuration.ProgressionRules.Retail ? Legacy.Server.Game.Scenario.RetailHouse.ItemTypes : CityMarketCatalog.ItemTypeCapacity);
            var points = outcome.Economy?.LegacyPoints ?? current.LegacyPoints;
            result = outcome.Outcome switch
            {
                ItemPurchaseOutcome.Purchased => Answer(session, task, sequence, 0, points, $"bought {rows}"),
                ItemPurchaseOutcome.InsufficientLegacyPoints => Answer(session, task, sequence, CityAntiquesWireCodec.InsufficientLegacyPoints, points, $"not enough Legacy Points for {rows}"),
                ItemPurchaseOutcome.StackLimit => Answer(session, task, sequence, CityAntiquesWireCodec.StackLimit, points, $"stack limit for {rows}"),
                ItemPurchaseOutcome.InventoryChanged => Answer(session, task, sequence, CityAntiquesWireCodec.InventoryChanged, points, $"invalid rows or item-type capacity for {rows}"),
                _ => Answer(session, task, sequence, CityAntiquesWireCodec.Failure, points, "unknown character"),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Antiques task {task} save failed ({exception.GetType().Name}); nothing was bought.");
            result = Answer(session, task, sequence, CityAntiquesWireCodec.Failure, current.LegacyPoints, "save failed");
        }
        return true;
    }

    private static CityAntiquesCatalog.Offer Offer(ushort task, ushort itemId) =>
        CityAntiquesCatalog.TryFind(task, itemId, out var offer) ? offer : throw new ArgumentOutOfRangeException(nameof(itemId));

    private static GameProtocolResult Answer(GameSessionContext session, ushort task, int sequence, int code, long points, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Antiques task {task} request {sequence}: result 0x{code:X8}, Legacy Points {points} ({reason}).");
        return GameProtocolResult.One(CityAntiquesWireCodec.BuildPurchaseResult(sequence, code, points));
    }
}
