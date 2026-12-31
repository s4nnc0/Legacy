using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House Forge (<see cref="ForgeTestingRule"/>).</summary>
public static class HouseForge
{
    /// <summary>The crafter the list shows: Technology 110, crafting skill 50, no bonus.</summary>
    public const byte Technology = 110, TechnologyBonus = 0, CraftingSkill = 50;

    /// <summary>No forge offset at home.</summary>
    public const uint Offset = 0;

    /// <summary>The chance of an Add Element at a placed forge in percent; null: the client's own rate.</summary>
    public static int? SuccessPercent { get; set; } = 100;

    /// <summary>The offset of the Add Element list: with a set chance the confirm shows the client's highest rate.</summary>
    private static uint ShownOffset => SuccessPercent is null ? Offset : ForgeChiRules.ClientGrowthOffset;

    /// <summary>A success is a special elemental upgrade (7:1122) when the roll of 100 is below 1.</summary>
    public const int SpecialChance = 1;

    /// <summary>A failure keeps the orb (7:920) when the roll of 100 is below 50, else the orb is lost (7:919).</summary>
    public const int OrbKeptChance = 50;

    public const int RollRange = 100;

    /// <summary>Legacy Points per Ore.</summary>
    public const uint OrePrice = 12;

    /// <summary>The most Ore a character holds.</summary>
    public const int OreMaximum = 255;

    private static ForgeTestingRule _rule = ForgeTestingRule.Off;
    // Native task 454 shares task 291's list/action/result layout.
    private static readonly ushort[] ForgeMenu = [ForgeWireCodec.AddElementTask, ForgeWireCodec.ChiTask];

    /// <summary>The rolls: success (below the shown rate), special elemental upgrade and orb kept, each of 100.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    public static ForgeTestingRule Rule => _rule;

    /// <summary>The Antiques Dealer's Purchase carries Ore (292).</summary>
    public static bool OreAtAntiques => _rule != ForgeTestingRule.Off;

    public static void Use(ForgeTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.forge must be off, house or houseBlueBar.");
        _rule = rule;
    }

    /// <summary>The start line of testing.forge.</summary>
    public static string StartLine(ForgeTestingRule rule) =>
        $"House Forge: {rule} (" + (rule == ForgeTestingRule.Off
            ? "a House Forge opens no menu; the Antiques Dealer sells no Ore"
            : "a placed Forge, Heavy Forge, Large Forge or Masters Forge in the House opens Add Element: Level 2 orbs only, " +
              $"2 Ore per weapon level on every attempt, no gold, {(SuccessPercent is { } percent ? $"{percent}% success" : "the client's own rate")} (Technology {Technology}, skill " +
              $"{CraftingSkill}, the forge's tier); a failure keeps the orb in {OrbKeptChance} of {RollRange}; " +
              (rule == ForgeTestingRule.HouseBlueBar
                  ? "every success below 5 elemental blue bars adds one bar"
                  : $"a success adds one elemental blue bar in {SpecialChance} of {RollRange}") +
              $"; the Antiques Dealer's Purchase sells Ore for {OrePrice} Legacy Points each, at most {OreMaximum} held") + ").";

    /// <summary>The menu of a placed piece of furniture: Add Element and Chi while the rule is on, else null.</summary>
    public static IReadOnlyList<ushort>? RowsFor(int template) =>
        _rule != ForgeTestingRule.Off && ForgeRules.TierOf(template) != 0 ? ForgeMenu : null;

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Template, ushort Task, int Sequence, uint Nonce,
        IReadOnlyDictionary<byte, ArmoryRosterEntry> Rows, IReadOnlyDictionary<byte, WeaponInstance> Saved,
        IReadOnlyDictionary<ushort, int> Orbs);

    private sealed record IssuedOre(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Sequence);

    private sealed class ForgeSession
    {
        public IssuedList? List { get; set; }
        public IssuedOre? Ore { get; set; }
        public int LastOreSequence { get; set; } = int.MinValue;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, ForgeSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_rule == ForgeTestingRule.Off || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction))
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task is ForgeWireCodec.AddElementTask or ForgeWireCodec.ChiTask)
        {
            if (opcode == GameOpcode.SceneTaskData)
                return packet.Length == 13 && TryList(session, packet, world, repository, weapons, task, out result);
            return task == ForgeWireCodec.ChiTask
                ? TryChi(session, packet, world, repository, out result)
                : TryAddElement(session, packet, world, repository, out result);
        }
        if (task == ForgeWireCodec.OreTask)
        {
            if (opcode == GameOpcode.SceneTaskData)
                return packet.Length == 13 && TryOreList(session, packet, world, repository, out result);
            return TryOrePurchase(session, packet, world, repository, out result);
        }
        return false;
    }

    /// <summary>
    /// The template of the placed forge the target names in the character's own House (the first row of that slot, as the click reads it),
    /// or 0.
    /// </summary>
    public static int ForgeAt(GameSessionContext session, Character character, WorldSnapshot world, int target)
    {
        var slot = target & 0x00FFFFFF;
        if ((target & unchecked((int)0xFF000000)) != 0x01000000 || slot >= byte.MaxValue || session.PendingSceneKey != 0 ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return 0;
        var template = character.HouseFurniture is { } furniture
            ? furniture.FirstOrDefault(item => item.Slot == slot && item.Orientation != HouseFurnitureItem.StoredOrientation)?.TemplateId ?? 0
            : scene.Objects.FirstOrDefault(item => item.Slot == slot && item.Orientation != HouseFurnitureItem.StoredOrientation)?.TemplateId ?? 0;
        return ForgeRules.TierOf(template) != 0 ? template : 0;
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, ushort task, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Forge task {task} request {sequence}: refused 0x{BlacksmithWireCodec.UnableToProcess:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, BlacksmithWireCodec.UnableToProcess, task));
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        state.List = null;
        var template = ForgeAt(session, character, world, target);
        if (template == 0 || mode != ArmoryWireCodec.InteractionMode)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, task,
                $"target 0x{target:X8} mode {mode} is no placed forge of this House");
            return true;
        }

        var rows = new Dictionary<byte, ArmoryRosterEntry>();
        var saved = new Dictionary<byte, WeaponInstance>();
        var skipped = new List<string>();
        foreach (var copy in character.Weapons
                     .OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity - 1)
            {
                skipped.Add($"#{copy.Id} (list full)");
                continue;
            }
            // One unreadable copy never fails the panel: it is left out and logged.
            if (!weapons.TryGet(copy.CatalogId, out var definition))
            {
                skipped.Add($"#{copy.Id} (catalog {copy.CatalogId} unknown)");
                continue;
            }
            try
            {
                copy.Validate();
                var shown = definition.IsReleased ? definition : definition with { Availability = 1 };
                var entry = new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(copy)), shown);
                var token = BlacksmithWireCodec.TokenFor(rows.Count);
                ArmoryWireCodec.BuildRecord(token, entry);
                rows[token] = entry;
                saved[token] = copy;
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        var materials = task == ForgeWireCodec.ChiTask ? ForgeChiRules.Stones : ForgeRules.Orbs;
        var orbs = materials.Select(orb => (Orb: orb, Held: economy.QuantityOf(orb))).Where(orb => orb.Held > 0).ToArray();
        var ore = economy.QuantityOf(ForgeRules.Ore);
        if (OreSupply.Infinite) ore = OreSupply.Held;
        var tier = task == ForgeWireCodec.ChiTask ? ForgeChiRules.TierOf(template) : ForgeRules.TierOf(template);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        var ordered = rows.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, template, task, sequence, nonce, rows, saved, orbs.ToDictionary(orb => orb.Orb, orb => orb.Held));
        result = GameProtocolResult.One(ForgeWireCodec.BuildList(sequence, task, ordered, orbs, ore,
            economy.Gold, new ForgeWireCodec.Profile(Technology, CraftingSkill, 0, TechnologyBonus, tier,
                task == ForgeWireCodec.ChiTask ? ForgeChiRules.ClientGrowthOffset : ShownOffset), nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Forge 0x{target:X8} (template {template}, tier {tier}) task {task} list: " +
            $"{ordered.Length} weapons, gold {economy.Gold}, Ore {ore}, materials " +
            string.Join("/", materials.Select(orb => $"{orb}:{economy.QuantityOf(orb)}")) +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryAddElement(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        var state = Sessions.GetOrCreateValue(session);
        var list = state.List;
        // The list is single use: every action answers, and a new attempt needs a new list.
        state.List = null;
        result = GameProtocolResult.None;
        GameProtocolResult Refusal(string reason) =>
            Refuse(session, GameOpcode.SceneTaskAction, sequence, ForgeWireCodec.AddElementTask, reason);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return false;
        if (list is null || list.Task != ForgeWireCodec.AddElementTask || !ReferenceEquals(list.World, world) || list.Account != session.AccountId ||
            list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0)
        {
            result = Refusal("no list issued in this scene");
            return true;
        }
        if (!ForgeWireCodec.TryParseAction(packet, out var action) || action.Task != list.Task || action.Target != list.Target || action.Mode != list.Mode ||
            action.Sequence <= list.Sequence || action.I != 0 || action.J != unchecked((uint)list.Sequence) || action.K != 0 ||
            action.L != list.Nonce)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (ForgeAt(session, character, world, list.Target) != list.Template)
        {
            result = Refusal($"the forge at 0x{list.Target:X8} is gone");
            return true;
        }
        if (!list.Saved.TryGetValue(action.Token, out var saved) || !list.Rows.TryGetValue(action.Token, out var row) ||
            !list.Orbs.TryGetValue(action.Orb, out var held) || held < 1)
        {
            result = Refusal($"token {action.Token} or orb {action.Orb} not issued");
            return true;
        }
        if (saved.IsLocked || !BlacksmithRules.StatusAllowsTemper(saved.CatalogId, WeaponArsenal.Status) ||
            !ForgeRules.TryAddElement(saved.ElementType, saved.ElementLevel, action.Orb, out var type, out var level))
        {
            result = Refusal($"copy #{saved.Id} {ForgeRules.ElementName(saved.ElementType)} {saved.ElementLevel} with orb {action.Orb}, " +
                $"locked {saved.IsLocked}");
            return true;
        }

        var rank = row.Definition.Rank;
        var ore = ForgeRules.OreFor(rank);
        var tier = ForgeRules.TierOf(list.Template);
        var rate = SuccessPercent ?? ForgeRules.ShownPercent(ForgeRules.RatePercent(rank, level, Technology, CraftingSkill, tier, communal: false),
            (int)Offset);
        var roll = Roll(RollRange);
        var success = roll < rate;
        var special = success && saved.ElementalSpecialUpgradeBars < WeaponInstance.MaximumElementalSpecialUpgradeBars &&
            (_rule == ForgeTestingRule.HouseBlueBar || Roll(RollRange) < SpecialChance);
        var kept = !success && Roll(RollRange) < OrbKeptChance;
        var updated = success
            ? saved with
            {
                ElementType = type,
                ElementLevel = level,
                ElementalDurability = WeaponInstance.MaximumDurability,
                ElementalSpecialUpgradeBars = checked((byte)(saved.ElementalSpecialUpgradeBars + (special ? 1 : 0))),
            }
            : saved;
        updated.Validate();
        var items = new List<ItemStack> { new(ForgeRules.Ore, ore) };
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        if (!kept)
            items.Add(new ItemStack(action.Orb, 1));
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, new WeaponServiceCharge(0, 0, items));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Forge add element save failed ({exception.GetType().Name}); nothing changed.");
            result = Refusal("save failed");
            return true;
        }
        if (outcome.Outcome != WeaponServiceOutcome.Applied)
        {
            result = Refusal($"{outcome.Outcome}: {ore} Ore and orb {action.Orb} for copy #{saved.Id}");
            return true;
        }
        var code = success ? (special ? 0u : 1u) : (kept ? 3u : 2u);
        result = GameProtocolResult.One(ForgeWireCodec.BuildResult(action.Sequence, ForgeWireCodec.AddElementTask, code, ore, 0,
            CraftingSkill, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Definition)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Forge add element: weapon #{saved.Id} catalog {saved.CatalogId} L{rank + 1} " +
            $"{ForgeRules.ElementName(saved.ElementType)} {saved.ElementLevel} -> {ForgeRules.ElementName(updated.ElementType)} " +
            $"{updated.ElementLevel} with orb {action.Orb}, rate {rate}% (roll {roll}): {(success ? "success" : "failure")}, " +
            $"special {(special ? "yes" : "no")} (bars {updated.ElementalSpecialUpgradeBars}), orb {(kept ? "kept" : "used")}, " +
            $"-{ore} Ore (now {outcome.Economy!.QuantityOf(ForgeRules.Ore)}).");
        if (outcome.ArsenalCopyKept)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
        return true;
    }

    // Chi advances the meter on every valid action, not a success/failure roll.
    private static bool TryChi(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var state = Sessions.GetOrCreateValue(session);
        var list = state.List;
        state.List = null;
        result = GameProtocolResult.None;
        GameProtocolResult Refusal(string reason) =>
            Refuse(session, GameOpcode.SceneTaskAction, sequence, ForgeWireCodec.ChiTask, reason);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null) return false;
        if (list is null || list.Task != ForgeWireCodec.ChiTask || !ReferenceEquals(list.World, world) ||
            list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0)
        {
            result = Refusal("no Chi list issued in this scene");
            return true;
        }
        if (!ForgeWireCodec.TryParseAction(packet, out var action) || action.Task != list.Task ||
            action.Target != list.Target || action.Mode != list.Mode || action.Sequence <= list.Sequence ||
            action.I != 0 || action.J != unchecked((uint)list.Sequence) || action.K != 0 || action.L != list.Nonce ||
            ForgeAt(session, character, world, list.Target) != list.Template)
        {
            result = Refusal("malformed, foreign, replayed or moved forge");
            return true;
        }
        if (!list.Saved.TryGetValue(action.Token, out var saved) || !list.Rows.TryGetValue(action.Token, out var row) ||
            !list.Orbs.TryGetValue(action.Orb, out var held) || held < 1 ||
            saved.IsLocked || saved.UsedTemperPoints == 0 ||
            !BlacksmithRules.StatusAllowsTemper(saved.CatalogId, WeaponArsenal.Status))
        {
            result = Refusal("weapon or stone is not eligible for Chi");
            return true;
        }
        var rank = row.Definition.Rank;
        var tier = ForgeChiRules.TierOf(list.Template);
        if (!ForgeChiRules.TryAdvance(saved, action.Orb, rank, Technology, CraftingSkill, tier,
                out var updated, out var gain))
        {
            result = Refusal("invalid Chi stone or this type already has three stars");
            return true;
        }
        var ore = ForgeChiRules.OreFor(rank);
        var special = updated.ChiSpeedBonus > saved.ChiSpeedBonus;
        var items = new List<ItemStack> { new(ForgeRules.Ore, ore), new(action.Orb, 1) };
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, new WeaponServiceCharge(0, 0, items));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Forge Chi save failed ({exception.GetType().Name}); nothing changed.");
            result = Refusal("save failed");
            return true;
        }
        if (outcome.Outcome != WeaponServiceOutcome.Applied)
        {
            result = Refusal($"{outcome.Outcome}: {ore} Ore and stone {action.Orb} for copy #{saved.Id}");
            return true;
        }
        result = GameProtocolResult.One(ForgeWireCodec.BuildResult(action.Sequence, ForgeWireCodec.ChiTask,
            special ? 0u : 1u, ore, 0, CraftingSkill,
            new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Definition)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Forge Chi: weapon #{saved.Id} catalog {saved.CatalogId} L{rank + 1}, " +
            $"type {saved.ChiType}->{updated.ChiType}, stars {saved.ChiLevel}->{updated.ChiLevel}, " +
            $"progress {saved.StoredChiProgress}->{updated.StoredChiProgress} (+{gain}), " +
            $"speed +{saved.ChiSpeedBonus}->+{updated.ChiSpeedBonus}, stone {action.Orb}, Ore {ore}.");
        return true;
    }

    private static bool TryOreList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, ForgeWireCodec.OreTask, CityAntiquesCatalog.AntiquesDealerRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        var state = Sessions.GetOrCreateValue(session);
        state.Ore = new IssuedOre(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, sequence);
        var held = economy.QuantityOf(ForgeRules.Ore);
        if (OreSupply.Infinite) held = OreSupply.Held; // The client locks the Ore row at 255
        result = GameProtocolResult.One(ForgeWireCodec.BuildOreList(sequence, economy.LegacyPoints, OrePrice, held));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Antiques Dealer 0x{target:X8} task 292 Ore: Legacy Points {economy.LegacyPoints}, " +
            $"{OrePrice} each, {held} held.");
        return true;
    }

    /// <summary>The Ore sold for a request: the quantity asked, at most 255 − held and the Legacy Points over the price.</summary>
    internal static int OreQuantity(int asked, int held, long legacyPoints) =>
        (int)Math.Max(0, Math.Min(Math.Min(asked, OreMaximum - held), legacyPoints / OrePrice));

    private static bool TryOrePurchase(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.Ore is not { } list || !ReferenceEquals(list.World, world) ||
            list.Account != session.AccountId || list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, ForgeWireCodec.OreTask, CityAntiquesCatalog.AntiquesDealerRole))
            return false;
        var economies = (ICharacterEconomyRepository)repository;
        var current = economies.GetEconomy(session.AccountId, session.CharacterId);
        if (current is null)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        GameProtocolResult Answer(int code, long points, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Antiques task 292 request {sequence}: result 0x{code:X8}, Legacy Points {points} ({reason}).");
            return GameProtocolResult.One(ForgeWireCodec.BuildOreResult(sequence, code, points));
        }
        if (!ForgeWireCodec.TryParseOrePurchase(packet, out var purchase) || purchase.Target != list.Target ||
            purchase.Mode != list.Mode || sequence <= list.Sequence || sequence <= state.LastOreSequence)
        {
            result = Answer(BlacksmithWireCodec.UnableToProcess, current.LegacyPoints, "malformed, foreign or replayed request");
            return true;
        }
        state.LastOreSequence = sequence;
        var held = current.QuantityOf(ForgeRules.Ore);
        if (OreSupply.Infinite) held = OreSupply.Held; // The cap 255 − held is 0
        // The panel caps the quantity at 255 − held and at the Legacy Points over the price, from the list's values.
        var quantity = OreQuantity(purchase.Quantity, held, current.LegacyPoints);
        var asked = $"{purchase.Quantity} Ore (item {purchase.Item}, u32 {purchase.Reserved})";
        if (quantity == 0)
        {
            result = Answer(0, current.LegacyPoints, $"asked {asked}, nothing left to sell (held {held})");
            return true;
        }
        try
        {
            var outcome = economies.PurchaseItemsWithLegacyPoints(session.AccountId, session.CharacterId, list.CharacterCreatedAt,
                [new ItemPurchaseLine(ForgeRules.Ore, quantity, OrePrice, OreMaximum)], CityMarketCatalog.ItemTypeCapacity);
            var points = outcome.Economy?.LegacyPoints ?? current.LegacyPoints;
            result = outcome.Outcome == ItemPurchaseOutcome.Purchased
                ? Answer(0, points, $"asked {asked}, bought {quantity} for {quantity * OrePrice} Legacy Points, now {outcome.Economy!.QuantityOf(ForgeRules.Ore)} held")
                : Answer(BlacksmithWireCodec.UnableToProcess, points, $"asked {asked}: {outcome.Outcome}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Antiques task 292 save failed ({exception.GetType().Name}); nothing was bought.");
            result = Answer(BlacksmithWireCodec.UnableToProcess, current.LegacyPoints, "save failed");
        }
        return true;
    }
}
