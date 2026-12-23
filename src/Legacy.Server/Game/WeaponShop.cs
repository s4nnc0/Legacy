using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class WeaponShop
{
    private static volatile WeaponShopTestingRule _rule = WeaponShopTestingRule.Off;

    [ThreadStatic] private static bool t_layout;

    /// <summary>The Armory's menu under the rule: Equip and Discard.</summary>
    public static IReadOnlyList<ushort> ArmoryRows { get; } = [ArmoryWireCodec.TaskId, WeaponShopWireCodec.DiscardTask];

    public static WeaponShopTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool Active => _rule != WeaponShopTestingRule.Off;

    /// <summary>Whether the Blacksmith's menu gets Weapons (false while <see cref="WithWeapons"/> asks for the menu without it).</summary>
    public static bool AtBlacksmith => _rule == WeaponShopTestingRule.Blacksmith && !t_layout;

    public static void Use(WeaponShopTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.weaponShop must be off or blacksmith; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.weaponShop.</summary>
    public static string StartLine(WeaponShopTestingRule rule) =>
        $"Weapon shop: {rule} (" + (rule == WeaponShopTestingRule.Off
            ? "no weapon is sold for gold: the Blacksmith's menu, the Merchant's Sell and the Armory's Equip unchanged"
            : $"the Blacksmith's menu starts with Weapons (128): every rank of every line of the testing arsenal's weapons (without " +
              $"one, every released player weapon), ranks the client does not release only for characters the arsenal names, " +
              $"{WeaponShopStock.BuyPricePerLevel} gold a level, no fee, at most {WeaponShopStock.MaximumResults} rows a search; " +
              $"the Merchant's Sell > Weapons pays {WeaponShopStock.SellPricePerLevel} gold a level; the Armory offers Equip and " +
              "Discard; the equipped weapon is never sold or discarded, a sold or discarded arsenal copy ends its record; the House " +
              "Armory keeps the arsenal's lent rows") + ").";

    /// <summary>The Blacksmith's menu with Weapons first.</summary>
    public static IReadOnlyList<CityNpcMenus.MenuRow>? WithWeapons(Func<ushort, IReadOnlyList<CityNpcMenus.MenuRow>?> layoutFor)
    {
        ArgumentNullException.ThrowIfNull(layoutFor);
        t_layout = true;
        try
        {
            return [new CityNpcMenus.MenuRow(CityNpcMenus.BrokerWeapons), .. layoutFor(CityMarketServices.BlacksmithRole) ?? []];
        }
        finally
        {
            t_layout = false;
        }
    }

    /// <summary>
    /// Whether <paramref name="target"/> is a placed Armory (template 5) of the character's own House, as the click reads it.
    /// </summary>
    public static bool ArmoryAt(GameSessionContext session, Character character, WorldSnapshot world, int target)
    {
        var slot = target & 0x00FFFFFF;
        if ((target & unchecked((int)0xFF000000)) != 0x01000000 || slot >= byte.MaxValue || session.PendingSceneKey != 0 ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return false;
        return character.HouseFurniture is { } furniture
            ? furniture.FirstOrDefault(row => row.Slot == slot) is { TemplateId: 5 } own && own.Orientation != HouseFurnitureItem.StoredOrientation
            : scene.Objects.FirstOrDefault(row => row.Slot == slot) is { TemplateId: 5 } starter &&
              starter.Orientation != HouseFurnitureItem.StoredOrientation;
    }

    private sealed record Issued(WorldSnapshot World, int Account, int Character, DateTimeOffset CreatedAt, int Scene, int Target,
        byte Mode, IReadOnlyDictionary<byte, (int Id, ushort Catalog)> Tokens);

    private sealed class ShopSession
    {
        public Issued? Shop { get; set; }
        public Issued? Sell { get; set; }
        public Issued? Discard { get; set; }
        public int LastSequence { get; set; } = int.MinValue;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, ShopSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_rule == WeaponShopTestingRule.Off || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            weapons.IsEmpty || repository is not (ITestingArsenalRepository and ICharacterEconomyRepository))
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Sessions.Remove(session);
            return false;
        }
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction))
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var data = opcode == GameOpcode.SceneTaskData;
        if (data && packet.Length != 13)
            return false;
        return task switch
        {
            WeaponShopWireCodec.ShopTask when data => TryOpenShop(session, packet, world, repository, weapons, out result),
            WeaponShopWireCodec.ShopTask => TryShopAction(session, packet, world, repository, weapons, out result),
            WeaponShopWireCodec.SellTask when data => TrySellList(session, packet, world, repository, weapons, out result),
            WeaponShopWireCodec.SellTask => TrySale(session, packet, world, repository, weapons, out result),
            WeaponShopWireCodec.DiscardTask when data => TryDiscardList(session, packet, world, repository, weapons, out result),
            WeaponShopWireCodec.DiscardTask => TryDiscard(session, packet, world, repository, weapons, out result),
            _ => false,
        };
    }

    // ---- Weapons (128) at the Blacksmith

    private static bool TryOpenShop(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, WeaponShopWireCodec.ShopTask, CityMarketServices.BlacksmithRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var lines = WeaponShopStock.LinesFor(character, weapons);
        var state = Sessions.GetOrCreateValue(session);
        state.Shop = new Issued(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey, target,
            packet[8], new Dictionary<byte, (int, ushort)>());
        result = GameProtocolResult.One(WeaponShopWireCodec.BuildShopOpening(sequence, economy.Gold, StatusOf(character),
            WeaponShopStock.Flags(lines)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} Weapons: {lines.Count} line(s), " +
            $"{lines.Sum(line => line.Rows.Count)} weapon(s) for character {character.Id}, gold {economy.Gold}.");
        return true;
    }

    private static bool TryShopAction(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < WeaponShopWireCodec.RequestHeaderLength || !Sessions.TryGetValue(session, out var state) ||
            state.Shop is not { } issued || !Current(session, world, issued, BinaryPrimitives.ReadInt32BigEndian(packet[9..])) ||
            !CityMarketServices.IsOpenRow(session, world, issued.Target, WeaponShopWireCodec.ShopTask, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var command = WeaponShopWireCodec.CommandOf(packet);
        var economies = (ICharacterEconomyRepository)repository;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null || character.CreatedAt != issued.CreatedAt)
            return false;
        var replayed = sequence <= state.LastSequence;
        state.LastSequence = Math.Max(state.LastSequence, sequence);
        if (command == WeaponShopWireCodec.PurchaseCommand)
        {
            var purchase = WeaponShopWireCodec.TryParsePurchase(packet);
            result = Purchase(session, repository, weapons, issued, character, economy, sequence, replayed, purchase);
            return true;
        }
        var search = command == WeaponShopWireCodec.SearchCommand ? WeaponShopWireCodec.TryParseSearch(packet) : null;
        if (replayed || search is null || search.Kind != 0 || search.Mode != issued.Mode)
        {
            result = GameProtocolResult.One(WeaponShopWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, WeaponShopWireCodec.ShopTask));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith Weapons request {sequence} (command {command}): refused, " +
                "malformed, foreign or replayed.");
            return true;
        }
        var lines = WeaponShopStock.LinesFor(character, weapons);
        var offers = WeaponShopStock.Search(lines, search.Key, search.Variant, search.MinimumIndex, search.MaximumIndex, search.MaximumPrice);
        result = GameProtocolResult.One(WeaponShopWireCodec.BuildSearchResult(sequence, economy.Gold, ArmorySlots.Capacity,
            character.Weapons.Count, offers));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith Weapons search {sequence} (line 0x{search.Key:X}/{search.Variant}, " +
            $"levels {search.MinimumIndex + 1}..{(search.MaximumIndex >= 5 ? 6 : search.MaximumIndex + 1)}, price <= {search.MaximumPrice}): " +
            $"{offers.Count} row(s).");
        return true;
    }

    private static GameProtocolResult Purchase(GameSessionContext session, IGameRepository repository, ClientWeaponCatalog weapons,
        Issued issued, Character character, CharacterEconomy economy, int sequence, bool replayed,
        WeaponShopWireCodec.PurchaseRequest? request)
    {
        var catalogId = request?.CatalogId ?? 0;
        GameProtocolResult Answer(int code, long gold, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith Weapons purchase {sequence} of {catalogId} for character " +
                $"{character.Id}: result 0x{code:X8}, gold {gold} ({reason}).");
            return GameProtocolResult.One(WeaponShopWireCodec.BuildPurchaseResult(sequence, code, catalogId, gold));
        }
        if (replayed || request is null || request.Kind != 0 || request.Quantity != 1 || request.Mode != issued.Mode)
            return Answer(WeaponShopWireCodec.InventoryChanged, economy.Gold, "malformed, foreign or replayed request");
        var definition = WeaponShopStock.Find(WeaponShopStock.LinesFor(character, weapons), request.Listing);
        if (definition is null || definition.CatalogId != request.CatalogId)
            return Answer(WeaponShopWireCodec.InventoryChanged, economy.Gold, $"listing 0x{request.Listing:X8} is not offered");
        var price = WeaponShopStock.BuyPrice(definition.Rank);
        if (request.Price != price || request.Fee != 0)
            return Answer(WeaponShopWireCodec.PriceChanged, economy.Gold, $"price {request.Price} fee {request.Fee}, the price is {price}");
        var capacity = ArmorySlots.Capacity;
        if (character.Weapons.Count >= capacity)
            return Answer(WeaponShopWireCodec.ArmoryFull, economy.Gold, $"{character.Weapons.Count} of {capacity} weapons held");
        if (economy.Gold < price)
            return Answer(WeaponShopWireCodec.InsufficientGold, economy.Gold, $"the price is {price}");
        WeaponTradeResult traded;
        try
        {
            traded = ((ITestingArsenalRepository)repository).TradeWeapons(session.AccountId, character.Id, issued.CreatedAt,
                new WeaponTrade([], [new WeaponTradeCopy(definition.CatalogId, definition.Rank)], -price, capacity));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Answer(WeaponShopWireCodec.DataAccessError, economy.Gold, $"not saved ({exception.GetType().Name})");
        }
        var gold = traded.Economy?.Gold ?? economy.Gold;
        return traded.Outcome switch
        {
            WeaponTradeOutcome.Done => Answer(0, gold, $"bought, copy {traded.Added[0].Id}, rank {definition.Rank + 1}, " +
                $"{traded.Character?.Weapons.Count} weapon(s) held"),
            WeaponTradeOutcome.ArmoryFull => Answer(WeaponShopWireCodec.ArmoryFull, gold, "the storage holds the most weapons"),
            WeaponTradeOutcome.InsufficientGold => Answer(WeaponShopWireCodec.InsufficientGold, gold, "the storage's gold is short"),
            _ => Answer(WeaponShopWireCodec.DataAccessError, gold, $"the storage refused ({traded.Outcome})"),
        };
    }

    // ---- Sell ▸ Weapons (115) at the Merchant

    private static bool TrySellList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, WeaponShopWireCodec.SellTask, CityMarket.MerchantRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var rows = OwnRows(session, character, weapons, priced: true, out var tokens);
        Sessions.GetOrCreateValue(session).Sell = new Issued(world, session.AccountId, session.CharacterId, character.CreatedAt,
            session.CurrentSceneKey, target, packet[8], tokens);
        result = GameProtocolResult.One(WeaponShopWireCodec.BuildSellList(sequence, ArmorySlots.Capacity, economy.Gold, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant 0x{target:X8} Sell Weapons: {rows.Count} of {character.Weapons.Count} " +
            $"weapon(s) listed for character {character.Id}, gold {economy.Gold}.");
        return true;
    }

    private static bool TrySale(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < WeaponShopWireCodec.RequestHeaderLength || !Sessions.TryGetValue(session, out var state) ||
            state.Sell is not { } issued || !Current(session, world, issued, BinaryPrimitives.ReadInt32BigEndian(packet[9..])) ||
            !CityMarketServices.IsOpenRow(session, world, issued.Target, WeaponShopWireCodec.SellTask, CityMarket.MerchantRole))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var replayed = sequence <= state.LastSequence;
        state.LastSequence = Math.Max(state.LastSequence, sequence);
        GameProtocolResult Answer(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Merchant Sell Weapons request {sequence} of character {issued.Character}: " +
                $"result 0x{code:X8} ({reason}).");
            return GameProtocolResult.One(CityMarketWireCodec.BuildSaleResult(sequence, code, WeaponShopWireCodec.SellTask));
        }
        var parse = CityMarketWireCodec.TryParseRows(packet, WeaponShopWireCodec.SellTask, out var request);
        if (replayed || parse != CityMarketWireCodec.PurchaseParse.Parsed || request is null || request.Mode != issued.Mode ||
            request.Rows.Count > ClientWeaponCatalog.ArmoryWireCapacity)
        {
            result = Answer(CityMarketWireCodec.InventoryChanged, "malformed, foreign or replayed request");
            return true;
        }
        var ids = new List<int>();
        uint total = 0;
        foreach (var (catalogId, token) in request.Rows)
        {
            if (!issued.Tokens.TryGetValue(token, out var copy) || copy.Catalog != catalogId || ids.Contains(copy.Id) ||
                !weapons.TryGet(catalogId, out var definition))
            {
                result = Answer(CityMarketWireCodec.InventoryChanged, $"token {token} of {catalogId} was not listed");
                return true;
            }
            ids.Add(copy.Id);
            total += WeaponShopStock.SellPrice(definition.Rank);
        }
        WeaponTradeResult traded;
        try
        {
            traded = ((ITestingArsenalRepository)repository).TradeWeapons(session.AccountId, issued.Character, issued.CreatedAt,
                new WeaponTrade(ids, [], total, ArmorySlots.Capacity));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            result = Answer(CityMarketWireCodec.InventoryChanged, $"not saved ({exception.GetType().Name})");
            return true;
        }
        var sold = string.Join(", ", request.Rows.Select(row => $"{row.ItemId}"));
        result = traded.Outcome == WeaponTradeOutcome.Done
            ? Answer(0, $"sold {sold} for {total} gold, gold {traded.Economy?.Gold}, {traded.Character?.Weapons.Count} weapon(s) left")
            : Answer(CityMarketWireCodec.InventoryChanged, $"the storage refused {sold} ({traded.Outcome})");
        return true;
    }

    // ---- Discard (141) at the House Armory

    private static bool TryDiscardList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        state.Discard = null;
        if (mode != ArmoryWireCodec.InteractionMode || !ArmoryAt(session, character, world, target))
        {
            result = GameProtocolResult.One(WeaponShopWireCodec.BuildRefusal(GameOpcode.SceneTaskData, sequence, WeaponShopWireCodec.DiscardTask));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Armory Discard list {sequence}: refused, target 0x{target:X8} mode {mode} " +
                "is no placed Armory of this House.");
            return true;
        }
        var rows = OwnRows(session, character, weapons, priced: false, out var tokens);
        state.Discard = new Issued(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey, target,
            mode, tokens);
        result = GameProtocolResult.One(WeaponShopWireCodec.BuildDiscardList(sequence, ListStatusOf(character), character.Weapons.Count,
            ArmorySlots.Capacity, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Armory Discard list for character {character.Id}: {rows.Count} of " +
            $"{character.Weapons.Count} weapon(s).");
        return true;
    }

    private static bool TryDiscard(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < WeaponShopWireCodec.RequestHeaderLength || !Sessions.TryGetValue(session, out var state) ||
            state.Discard is not { } issued || !Current(session, world, issued, BinaryPrimitives.ReadInt32BigEndian(packet[9..])))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var replayed = sequence <= state.LastSequence;
        state.LastSequence = Math.Max(state.LastSequence, sequence);
        GameProtocolResult Refuse(string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Armory Discard request {sequence} of character {issued.Character}: refused ({reason}).");
            return GameProtocolResult.One(WeaponShopWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, WeaponShopWireCodec.DiscardTask));
        }
        var request = WeaponShopWireCodec.TryParseDiscard(packet);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (replayed || request is null || request.Mode != issued.Mode || character is null || character.CreatedAt != issued.CreatedAt ||
            !ArmoryAt(session, character, world, issued.Target))
        {
            result = Refuse("malformed, foreign or replayed request");
            return true;
        }
        if (!issued.Tokens.TryGetValue(request.Token, out var copy))
        {
            result = Refuse($"token {request.Token} was not listed");
            return true;
        }
        WeaponTradeResult traded;
        try
        {
            traded = ((ITestingArsenalRepository)repository).TradeWeapons(session.AccountId, issued.Character, issued.CreatedAt,
                new WeaponTrade([copy.Id], [], 0, ArmorySlots.Capacity));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            result = Refuse($"not saved ({exception.GetType().Name})");
            return true;
        }
        if (traded.Outcome != WeaponTradeOutcome.Done || traded.Character is not { } after)
        {
            result = Refuse($"the storage refused copy {copy.Id} ({traded.Outcome})");
            return true;
        }
        var rows = OwnRows(session, after, weapons, priced: false, out var tokens);
        state.Discard = issued with { Tokens = tokens };
        result = GameProtocolResult.One(WeaponShopWireCodec.BuildDiscardResult(sequence, after.Weapons.Count, ArmorySlots.Capacity,
            copy.Catalog, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Armory Discard request {sequence} of character {after.Id}: discarded copy " +
            $"{copy.Id} ({copy.Catalog}), {after.Weapons.Count} weapon(s) left.");
        return true;
    }

    /// <summary>The owned copies, the equipped one first with token 0, then by id with tokens 1..71.</summary>
    private static List<WeaponShopWireCodec.OwnRow> OwnRows(GameSessionContext session, Character character, ClientWeaponCatalog weapons,
        bool priced, out IReadOnlyDictionary<byte, (int Id, ushort Catalog)> tokens)
    {
        var rows = new List<WeaponShopWireCodec.OwnRow>();
        var issued = new Dictionary<byte, (int Id, ushort Catalog)>();
        var skipped = new List<string>();
        var next = 0;
        foreach (var copy in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1).ThenBy(item => item.Id))
        {
            if (rows.Count == WeaponShopWireCodec.MaximumRows)
            {
                skipped.Add($"#{copy.Id} (over {WeaponShopWireCodec.MaximumRows})");
                continue;
            }
            if (!weapons.TryGet(copy.CatalogId, out var definition))
            {
                skipped.Add($"#{copy.Id} (catalog {copy.CatalogId} unknown)");
                continue;
            }
            var equipped = copy.Id == character.EquippedWeaponInstanceId;
            var token = equipped ? (byte)0 : BlacksmithWireCodec.TokenFor(next);
            try
            {
                WeaponShopWireCodec.Record(token, copy, definition);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
                continue;
            }
            rows.Add(new WeaponShopWireCodec.OwnRow(token, copy, definition, priced ? WeaponShopStock.SellPrice(definition.Rank) : 0));
            if (!equipped)
            {
                issued[token] = (copy.Id, copy.CatalogId);
                next++;
            }
        }
        if (skipped.Count > 0)
            ConsoleLog.Info($"Game[{session.ConnectionId}] weapon shop list of character {character.Id}: {rows.Count} listed, " +
                $"left out {string.Join(", ", skipped)}.");
        tokens = issued;
        return rows;
    }

    /// <summary>
    /// The Status byte of the Weapons panel (wire 20): 13 for a character the testing arsenal names, as its weapon pages, else 0.
    /// </summary>
    private static byte StatusOf(Character character) => TestingArsenal.Current.Applies(character) ? WeaponArsenal.Status : (byte)0;

    /// <summary>The Status byte of the Discard list (wire 12): the arsenal pages' 13, else the retail Armory roster's 3.</summary>
    private static byte ListStatusOf(Character character) =>
        TestingArsenal.Current.Applies(character) ? WeaponArsenal.Status : ArmoryWireCodec.InteractionMode;

    private static bool Current(GameSessionContext session, WorldSnapshot world, Issued issued, int target) =>
        ReferenceEquals(issued.World, world) && issued.Account == session.AccountId && issued.Character == session.CharacterId &&
        issued.Scene == session.CurrentSceneKey && session.PendingSceneKey == 0 && issued.Target == target;
}
