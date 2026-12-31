using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House Loom (<see cref="LoomTestingRule"/>).</summary>
public static class HouseLoom
{
    /// <summary>The crafter the list shows: Technology 110, crafting skill 50, no bonus.</summary>
    public const byte Technology = 110, TechnologyBonus = 0, CraftingSkill = 50;

    /// <summary>No offset at home (h = 0: the confirm shows 7:967 "X%").</summary>
    public const uint Offset = 0;

    /// <summary>
    /// A success is a special elemental upgrade (outcome 0, 7:1122, one more elemental blue bar) when the roll of 100 is below 1.
    /// </summary>
    public const int SpecialChance = 1;

    /// <summary>
    /// A failure keeps the scroll (outcome 3, 7:906) when the roll of 100 is below 50, else the scroll is lost (outcome 2, 7:905).
    /// </summary>
    public const int ScrollKeptChance = 50;

    public const int RollRange = 100;

    private static LoomTestingRule _rule = LoomTestingRule.Off;
    private static readonly ushort[] LoomMenu = [LoomWireCodec.ElementTask];

    /// <summary>The rolls: success (below the shown rate), special elemental upgrade and scroll kept, each of 100.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    public static LoomTestingRule Rule => _rule;

    public static void Use(LoomTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.loom must be off or element.");
        _rule = rule;
    }

    /// <summary>The start line of testing.loom.</summary>
    public static string StartLine(LoomTestingRule rule) =>
        $"House Loom: {rule} (" + (rule == LoomTestingRule.Off
            ? "a House Loom opens no menu"
            : "a placed Loom, Hand Loom, Heavy Loom or Masters Loom in the House opens Add Element: head, torso, arms and legs " +
              "(no cape), the worn piece and the pieces the Wardrobe lists; Thermal Scroll, Crystalline Scroll, Blitz Scroll, Vorpal " +
              "Ward and Wind Ward; 1, 1, 2, 2, 3 Ore for the new level 1..5 on every attempt, no gold, the client's own rate " +
              $"(Technology {Technology}, skill {CraftingSkill}, the loom's tier: Loom 3, Hand Loom 5, Heavy Loom 7, Masters Loom " +
              $"{HouseLoomFurniture.MastersTier}); another element replaces the piece's at level 1; a failure keeps the scroll in " +
              $"{ScrollKeptChance} of {RollRange}; a success adds one elemental blue bar in {SpecialChance} of {RollRange} (at most " +
              $"{GearCraftLine.MaximumBars}); the House Wardrobe and ESC → Gear show the element; " +
              (LoomRules.Loaded
                  ? $"the +levels of {LoomRules.Pieces} gear pieces from the client's gear file"
                  : "the client's gear file is not loaded: every list is refused")) + ").";

    /// <summary>The menu of a placed piece of furniture: Add Element for a loom while the rule is on, else null.</summary>
    public static IReadOnlyList<ushort>? RowsFor(int template) =>
        _rule != LoomTestingRule.Off && LoomRules.IsLoom(template) ? LoomMenu : null;

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Template, int Sequence, uint Nonce, ushort[][] Rows,
        IReadOnlyDictionary<ushort, GearCraftLine> Lines, IReadOnlyDictionary<ushort, int> Scrolls, int Ore);

    private sealed class LoomSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, LoomSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_rule == LoomTestingRule.Off || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != LoomWireCodec.ElementTask)
            return false;
        if (opcode == GameOpcode.SceneTaskData)
            return packet.Length == 13 && TryList(session, packet, world, repository, out result);
        return TryAddElement(session, packet, world, repository, out result);
    }

    /// <summary>
    /// The template of the placed loom the target names in the character's own House (the first row of that slot, as the click reads it),
    /// or 0.
    /// </summary>
    public static int LoomAt(GameSessionContext session, Character character, WorldSnapshot world, int target)
    {
        var slot = target & 0x00FFFFFF;
        if ((target & unchecked((int)0xFF000000)) != 0x01000000 || slot >= byte.MaxValue || session.PendingSceneKey != 0 ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return 0;
        var template = character.HouseFurniture is { } furniture
            ? furniture.FirstOrDefault(item => item.Slot == slot && item.Orientation != HouseFurnitureItem.StoredOrientation)?.TemplateId ?? 0
            : scene.Objects.FirstOrDefault(item => item.Slot == slot && item.Orientation != HouseFurnitureItem.StoredOrientation)?.TemplateId ?? 0;
        return LoomRules.IsLoom(template) ? template : 0;
    }

    /// <summary>The rows of the five groups.</summary>
    internal static ushort[][] RowsOf(Character character) => WardrobeRows(character, null);

    internal static ushort[][] WardrobeRows(Character character, IGameRepository? repository)
    {
        if (repository is not null && TailorGearStore.Active(repository))
        {
            var owned = GearCloset.OwnedRows(character, repository, 0);
            owned[LoomWireCodec.CapeGroup] = [];
            return owned;
        }
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var catalog = LoomRules.Catalog;
        for (var group = 0; group < worn.Length; group++)
            if (worn[group] != 0 && !catalog.IsWearable(worn[group], (ClientGearCategory)group, character.Gender))
                worn[group] = 0;
        var stock = GearCloset.Rule == GearClosetTestingRule.Rows ? catalog.BuildInventoryRows(character.Gender, worn) : null;
        var rows = new ushort[LoomWireCodec.Groups][];
        for (var group = 0; group < rows.Length; group++)
            rows[group] = group == LoomWireCodec.CapeGroup
                ? []
                : stock is not null
                    ? stock[group]
                    : GearCloset.FixedPageOf([.. GearCloset.ListOf(character.Gender, (ClientGearCategory)group)], worn[group]);
        return rows;
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom task {LoomWireCodec.ElementTask} request {sequence}: refused " +
            $"0x{BlacksmithWireCodec.UnableToProcess:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, BlacksmithWireCodec.UnableToProcess,
            LoomWireCodec.ElementTask));
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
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
        var template = LoomAt(session, character, world, target);
        if (template == 0 || mode != ArmoryWireCodec.InteractionMode)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, $"target 0x{target:X8} mode {mode} is no placed loom of this House");
            return true;
        }
        if (!LoomRules.Loaded || character.Gender > 1 || !GearCraftStore.Supports(repository))
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, LoomRules.Loaded
                ? character.Gender > 1 ? $"gender {character.Gender}" : $"the storage {repository.GetType().Name} keeps no Loom lines"
                : "the client's gear file is not loaded");
            return true;
        }
        ushort[][] rows;
        IReadOnlyList<GearCraftLine> saved;
        try
        {
            rows = HouseLoom.WardrobeRows(character, repository);
            saved = GearCraftStore.Of(repository, session.AccountId, session.CharacterId);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, $"the Loom lines were not read ({failure.GetType().Name})");
            return true;
        }
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new LoomWireCodec.GearRecord[LoomWireCodec.Groups][];
        var marked = new byte[LoomWireCodec.Groups];
        for (var group = 0; group < rows.Length; group++)
        {
            groups[group] = [.. rows[group].Select(id => GearCrafts.RecordOf(id, GearCrafts.LineOf(saved, id)))];
            marked[group] = worn[group] == 0 ? (byte)0 : (byte)(Array.IndexOf(rows[group], worn[group]) + 1);
        }
        var scrolls = LoomRules.Scrolls.Select(item => (Item: item, Held: economy.QuantityOf(item))).Where(item => item.Held > 0).ToArray();
        if (LoomScrollSupply.Infinite) scrolls = LoomScrollSupply.Offered();
        var ore = economy.QuantityOf(LoomRules.Ore);
        if (OreSupply.Infinite) ore = OreSupply.Held;
        var tier = LoomRules.TierOf(template, HouseLoomFurniture.MastersTier);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, template, sequence, nonce, rows, saved.ToDictionary(line => line.CatalogId),
            scrolls.ToDictionary(item => item.Item, item => item.Held), ore);
        result = GameProtocolResult.One(LoomWireCodec.BuildElementList(sequence, groups, marked, scrolls, ore, economy.Gold,
            new ForgeWireCodec.Profile(Technology, CraftingSkill, 0, TechnologyBonus, tier, Offset), nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom 0x{target:X8} (template {template}, tier {tier}) task {LoomWireCodec.ElementTask} " +
            $"list: {string.Join(",", rows.Select(group => group.Length))} gear rows, worn rows {string.Join(",", marked)}, gold " +
            $"{economy.Gold}, Ore {ore}, scrolls " + string.Join("/", LoomRules.Scrolls.Select(item => $"{item}:{economy.QuantityOf(item)}")) +
            $", {saved.Count} piece(s) with a Loom line.");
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
        GameProtocolResult Refusal(string reason) => Refuse(session, GameOpcode.SceneTaskAction, sequence, reason);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return false;
        if (list is null || !ReferenceEquals(list.World, world) || list.Account != session.AccountId ||
            list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0)
        {
            result = Refusal("no list issued in this scene");
            return true;
        }
        if (!LoomWireCodec.TryParseAction(packet, out var action) || action.Target != list.Target || action.Mode != list.Mode ||
            action.Sequence <= list.Sequence || action.I != 0 || action.J != unchecked((uint)list.Sequence) || action.K != 0 ||
            action.L != list.Nonce)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (LoomAt(session, character, world, list.Target) != list.Template)
        {
            result = Refusal($"the loom at 0x{list.Target:X8} is gone");
            return true;
        }
        if (action.Group >= LoomWireCodec.CapeGroup || action.Row >= list.Rows[action.Group].Length ||
            !list.Scrolls.TryGetValue(action.Item, out var held) || held < 1)
        {
            result = Refusal($"group {action.Group} row {action.Row} or scroll {action.Item} not issued");
            return true;
        }
        var id = list.Rows[action.Group][action.Row];
        var expected = list.Lines.GetValueOrDefault(id);
        var before = GearCrafts.StateOf(id, expected);
        if (!LoomRules.TryAddGearElement(before.ElementType, before.ElementLevel, action.Item, out var type, out var level))
        {
            result = Refusal($"gear {id} {ForgeRules.ElementName(before.ElementType)} {before.ElementLevel} with scroll {action.Item}");
            return true;
        }
        var ore = LoomRules.OreForElement(level);
        if (list.Ore < ore)
        {
            result = Refusal($"{ore} Ore needed for level {level}, {list.Ore} held");
            return true;
        }

        var enhancement = LoomRules.EnhancementOf(id);
        var tier = LoomRules.TierOf(list.Template, HouseLoomFurniture.MastersTier);
        var rate = LoomRules.ShownPercent(LoomRules.ElementRate(CraftingSkill, Technology, level, enhancement, tier, communal: false), (int)Offset);
        var roll = Roll(RollRange);
        var success = roll < rate;
        var special = success && before.Bars < GearCraftLine.MaximumBars && Roll(RollRange) < SpecialChance;
        var kept = !success && Roll(RollRange) < ScrollKeptChance;
        var replaced = LoomRules.Replaces(before.ElementType, before.ElementLevel, action.Item);
        var updated = success
            ? before with
            {
                ElementType = type,
                ElementLevel = level,
                Bars = checked((byte)(before.Bars + (special ? 1 : 0))),
            }
            : null;
        updated?.Validate();
        var items = new List<ItemStack> { new(LoomRules.Ore, ore) };
        if (!kept)
            items.Add(new ItemStack(action.Item, 1));
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        if (LoomScrollSupply.Infinite) LoomScrollSupply.LeaveOut(items);
        GearCraftResult outcome;
        try
        {
            outcome = GearCraftStore.Apply(repository, session.AccountId, session.CharacterId, list.CharacterCreatedAt, id, expected,
                updated, items);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom add element save failed ({exception.GetType().Name}); nothing changed.");
            result = Refusal("save failed");
            return true;
        }
        if (outcome.Outcome != GearCraftOutcome.Applied)
        {
            result = Refusal($"{outcome.Outcome}: {ore} Ore and scroll {action.Item} for gear {id}");
            return true;
        }
        var after = updated ?? expected;
        var code = success ? (special ? 0u : 1u) : (kept ? 3u : 2u);
        result = GameProtocolResult.One(LoomWireCodec.BuildResult(action.Sequence, LoomWireCodec.ElementTask, code, ore, 0,
            CraftingSkill, GearCrafts.RecordOf(id, after)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom add element: gear {id}+{enhancement} {ForgeRules.ElementName(before.ElementType)} " +
            $"{before.ElementLevel} -> {ForgeRules.ElementName((after ?? before).ElementType)} {(after ?? before).ElementLevel} with scroll " +
            $"{action.Item}, rate {rate}% (roll {roll}, tier {tier}): {(success ? "success" : "failure")}" +
            (success && replaced ? $" (the built-in or earlier {ForgeRules.ElementName(before.ElementType)} {before.ElementLevel} replaced, 7:1166)" : "") +
            $", special {(special ? "yes" : "no")} (bars {(after ?? before).Bars}), scroll {(kept ? "kept" : "used")}, -{ore} Ore " +
            $"(now {outcome.Economy!.QuantityOf(LoomRules.Ore)}).");
        return true;
    }
}
