using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Antiques Dealer's native household furniture panel (125).</summary>
public static class CityFurniture
{
    private sealed record Issued(WorldSnapshot World, int Account, int Character, DateTimeOffset CreatedAt,
        int Scene, int Target, byte Mode, Scene House, ushort[] Offers);

    private sealed class ShopSession
    {
        public int Account;
        public int Character;
        public int LastPurchase = int.MinValue;
        public Issued? Catalog;

        /// <summary>The stock in this session's random order, and the batch of the next opening; a new order after the last.</summary>
        public ushort[] Order = [];
        public int NextBatch;

        public ushort[] Draw()
        {
            if (Order.Length == 0 || NextBatch >= CityFurnitureCatalog.BatchCount)
            {
                Order = [.. CityFurnitureCatalog.All];
                Random.Shared.Shuffle(Order);
                NextBatch = 0;
            }
            return Order.Skip(NextBatch++ * CityFurnitureCatalog.BatchSize).Take(CityFurnitureCatalog.BatchSize).ToArray();
        }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, ShopSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            if (Sessions.TryGetValue(session, out var old))
                old.Catalog = null;
            return false;
        }
        if (packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task != CityFurnitureWireCodec.Task)
        {
            if (opcode == GameOpcode.SceneTaskData && Sessions.TryGetValue(session, out var old))
                old.Catalog = null;
            return false;
        }
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            repository is not ICharacterEconomyRepository economies || !FurniturePurchaseStore.Supports(repository))
            return false;

        var state = Sessions.GetOrCreateValue(session);
        if (state.Account != session.AccountId || state.Character != session.CharacterId)
        {
            state.Account = session.AccountId;
            state.Character = session.CharacterId;
            state.Catalog = null;
            state.LastPurchase = int.MinValue;
        }
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
        {
            state.Catalog = null;
            var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
            if (!CityMarketServices.IsOpenRow(session, world, target, task, CityAntiquesCatalog.AntiquesDealerRole) ||
                !world.TryGetScene(Scenario.RetailHouse.HouseSceneId, out var house))
                return false;
            if (ProgressionRules.Retail)
                house = Scenario.RetailHouse.WithRemodel(house);
            var character = repository.GetCharacter(session.AccountId, session.CharacterId);
            var economy = economies.GetEconomy(session.AccountId, session.CharacterId);
            if (character is null || economy is null)
                return false;
            var rows = HouseForgeFurniture.RowsOf(character, house);
            var offers = state.Draw();
            result = GameProtocolResult.One(CityFurnitureWireCodec.Catalog(sequence, economy, house, rows, offers));
            state.Catalog = new(world, session.AccountId, session.CharacterId, character.CreatedAt,
                session.CurrentSceneKey, target, packet[8], house, offers);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Furniture shop: draw {state.NextBatch}/{CityFurnitureCatalog.BatchCount}, " +
                $"{offers.Length} offers at {CityFurnitureCatalog.Price} Legacy Points; {rows.Count} owned, {CityFurnitureCatalog.HouseLimit(house)} limit.");
            return true;
        }
        if (opcode != GameOpcode.SceneTaskAction)
            return false;

        if (state.Catalog is not { } issued || !ReferenceEquals(issued.World, world) ||
            issued.Account != session.AccountId || issued.Character != session.CharacterId ||
            issued.Scene != session.CurrentSceneKey ||
            !CityMarketServices.IsOpenRow(session, world, issued.Target, task, CityAntiquesCatalog.AntiquesDealerRole))
            return false;

        var current = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (current is null)
            return false;
        if (!CityFurnitureWireCodec.TryParsePurchase(packet, out var id) ||
            packet[8] != issued.Mode || BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != issued.Target ||
            !issued.Offers.Contains(id) || sequence <= state.LastPurchase)
        {
            result = Response(session, sequence, CityFurnitureWireCodec.Changed, id, current.LegacyPoints, "invalid or replayed request");
            return true;
        }
        state.LastPurchase = sequence;
        try
        {
            var outcome = FurniturePurchaseStore.Buy(repository, issued.Account, issued.Character, issued.CreatedAt, issued.House, id);
            var code = outcome.Outcome switch
            {
                FurniturePurchaseStore.Status.Purchased => 0,
                FurniturePurchaseStore.Status.Full => CityFurnitureWireCodec.Full,
                FurniturePurchaseStore.Status.NoAP => CityFurnitureWireCodec.InsufficientAP,
                FurniturePurchaseStore.Status.Invalid => CityFurnitureWireCodec.Changed,
                _ => CityFurnitureWireCodec.Failure,
            };
            result = Response(session, sequence, code, id, outcome.Economy?.LegacyPoints ?? current.LegacyPoints, outcome.Outcome.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Furniture purchase failed: {ex.GetType().Name}: {ex.Message}");
            result = Response(session, sequence, CityFurnitureWireCodec.Failure, id, current.LegacyPoints, "storage failure");
        }
        return true;
    }

    private static GameProtocolResult Response(GameSessionContext session, int sequence, int code, ushort id, long points, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Furniture purchase {id}: {reason}, result 0x{code:X8}, Legacy Points {points}.");
        return GameProtocolResult.One(CityFurnitureWireCodec.Answer(sequence, code, id, points));
    }
}
