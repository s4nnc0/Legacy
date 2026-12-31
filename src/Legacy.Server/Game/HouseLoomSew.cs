using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House Loom's Sew (<see cref="LoomSewTestingRule"/>).</summary>
public static class HouseLoomSew
{
    public const ushort SewTask = LoomSewWireCodec.SewTask;

    /// <summary>The shortcut's view of the Sew recipes.</summary>
    public const ushort InfoTask = 412;

    /// <summary>A failed sew keeps the cloth (outcome 3) when the roll of 100 is below this.</summary>
    public const int KeptChance = 50;

    public const int RollRange = 100;

    /// <summary>The rows a part.</summary>
    public const int SetRows = LoomWireCodec.RowsPerGroup;

    /// <summary>The cloths held on the list: the client's u8 wall.</summary>
    public const byte ClothHeld = byte.MaxValue;

    /// <summary>The rows of a page of the testing closet's Wardrobe (the worn piece takes the first of its 90).</summary>
    private const int ClosetPageRows = ClientGearCatalog.RowsPerGroup - 1;

    private static readonly ushort[] SewMenu = [LoomDyeRules.DyeTask, LoomWireCodec.ElementTask, SewTask];
    private static readonly string[] PartNames = ["head", "torso", "arms", "legs"];

    /// <summary>The sexes and the parts of the rows, in wire order (no value is narrowed while the rows are built).</summary>
    private static readonly byte[] Sexes = [0, 1];
    private static readonly ClientGearCategory[] Parts = [ClientGearCategory.Head, ClientGearCategory.Torso, ClientGearCategory.Arms, ClientGearCategory.Legs];

    /// <summary>The rule set at start (both roles).</summary>
    public static LoomSewTestingRule Rule { get; private set; }

    /// <summary>The rolls: success (below the shown rate) and the cloth kept, each of 100.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    private static int _storeCalls;
    private static SewTable? _table;

    /// <summary>Sew is on: testing.loomSew is not off and testing.loom is elementDye.</summary>
    public static bool Active => Rule != LoomSewTestingRule.Off && HouseLoomDye.On;

    /// <summary>A row of the list: the recipe and its base, product, cloth and +level.</summary>
    internal readonly record struct SewRow(ushort Key, ushort Cloth, ushort Base, ushort Product, byte Level);

    /// <summary>
    /// One set of the list of a sex: the five groups (the cape empty) and the recipes of its rows by key (the bitmap's keys).
    /// </summary>
    internal sealed class SewSet
    {
        public required string Name { get; init; }
        public required ImmutableArray<ImmutableArray<SewRow>> Groups { get; init; }
        public required FrozenDictionary<ushort, SewRow> Keys { get; init; }
    }

    /// <summary>The sets of both sexes and the Wardrobe list's index of every product, built once at start.</summary>
    private sealed class SewTable
    {
        public required ImmutableArray<ImmutableArray<SewSet>> Sets { get; init; }
        public required ImmutableArray<FrozenDictionary<ushort, int>> ClosetIndex { get; init; }
        public required int Union { get; init; }
    }

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt, int Scene,
        int Target, byte Mode, int Template, int Sequence, uint Nonce, SewSet Set, ushort[] Worn,
        IReadOnlyDictionary<ushort, GearCraftLine> Lines, IReadOnlyDictionary<ushort, int> Cloths, int Ore);

    private sealed class SewSession
    {
        public IssuedList? List { get; set; }

        /// <summary>The lists issued on the connection.</summary>
        public int Openings { get; set; }

        /// <summary>The last success not shown yet in the Wardrobe: the character, its sex and the product.</summary>
        public (int Character, byte Sex, ushort Product)? Sewn { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, SewSession> Sessions = new();

    /// <summary>
    /// Sets testing.loomSew once at start (both roles) and builds the rows; a value outside the enum is refused and the rule stays.
    /// </summary>
    public static void Use(LoomSewTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.loomSew must be off or infiniteCloth.");
        Rule = rule;
        _table = Active && LoomSewRules.Loaded ? Build(GearCloset.Rule == GearClosetTestingRule.Rows) : null;
    }

    /// <summary>The start line of testing.loomSew.</summary>
    public static string StartLine(LoomSewTestingRule rule, LoomTestingRule loom) =>
        $"House Loom sew: {rule} (" + (rule == LoomSewTestingRule.Off
            ? "a placed loom's menu is Dye and Add Element; task 289 unchanged"
            : "a placed loom's menu is Dye, Add Element, Sew; Sew: a cloth 178..184 and a base piece of the crafter's sex give the client's " +
              $"product of LoadData/4003/0000.bin table 14 ({LoomSewRules.ClothRecipes} recipes of cloth and base), the list's rows a part: " +
              $"{PartCounts(_table)}; every cloth shown {ClothHeld} and never taken, the Ore of the base's +level (at least 1) unless " +
              "testing.ores is infinite, no gold, the client's own rate; a failure keeps the cloth in " +
              $"{KeptChance} of {RollRange}; no Loom line is written; a sewn piece has a set colour (catalog byte 40) and the Dye refuses " +
              "it; the next Wardrobe opening shows the sewn piece's page" +
              (loom != LoomTestingRule.ElementDye
                  ? "; no effect: testing.loom is not elementDye"
                  : !LoomSewRules.Loaded
                      ? $"; the client's recipe file is not loaded ({LoomSewRules.Problem}): the Loom menu stays Dye and Add Element"
                      : "")) + ").";

    private static string PartCounts(SewTable? table)
    {
        if (table is null)
            return "none";
        var parts = new List<string>();
        var perOpening = 0;
        for (var part = 0; part < PartNames.Length; part++)
        {
            var first = table.Sets[0][0].Groups[part];
            var second = table.Sets[0][1].Groups[part];
            perOpening += first.Length;
            var text = $"{PartNames[part]} {first.Length}";
            if (!first.SequenceEqual(second) && first.Length > 0 && second.Length > 0)
                text += $" in two sets that alternate per opening (+{first.Min(row => (int)row.Level)}..+{first.Max(row => (int)row.Level)}, " +
                    $"+{second.Min(row => (int)row.Level)}..+{second.Max(row => (int)row.Level)})";
            if (table.Sets[1][0].Groups[part].Length != first.Length)
                text += $" (female {table.Sets[1][0].Groups[part].Length})";
            parts.Add(text);
        }
        return string.Join(", ", parts) + $" ({perOpening} recipes a sex in each opening, {table.Union} in all)";
    }

    /// <summary>The menu of a placed piece of furniture: Dye, Add Element and Sew for a loom while Sew acts, else null.</summary>
    public static IReadOnlyList<ushort>? RowsFor(int template) =>
        Active && LoomSewRules.Loaded && LoomRules.IsLoom(template) ? SewMenu : null;

    /// <summary>Sew acts and its rows are built (the menu row, the list, task 412 under a menu).</summary>
    private static bool InEffect => Active && LoomSewRules.Loaded && _table is not null;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Active || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction))
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task == InfoTask)
            return opcode == GameOpcode.SceneTaskData && packet.Length == 13 && session.ClickMenuOpen && InEffect &&
                TryRefuseInfo(session, packet, out result);
        if (task != SewTask)
            return false;
        if (opcode == GameOpcode.SceneTaskData)
            return packet.Length == 13 && TryList(session, packet, world, repository, out result);
        return TrySew(session, packet, world, repository, out result);
    }

    /// <summary>After a success, the next House Wardrobe opening of the same character on the connection.</summary>
    public static bool TryTakeWardrobePage(GameSessionContext session, Character character, out int page)
    {
        page = 0;
        ArgumentNullException.ThrowIfNull(character);
        if (!Active || !Sessions.TryGetValue(session, out var state) || state.Sewn is not { } sewn || sewn.Character != character.Id)
            return false;
        state.Sewn = null;
        if (WardrobePageOf(sewn.Sex, sewn.Product) is not { } found)
            return false;
        page = found;
        return true;
    }

    /// <summary>
    /// The closet page (89 rows a page) of a product in the Wardrobe list of its sex and part; null when it is not listed.
    /// </summary>
    internal static int? WardrobePageOf(byte sex, ushort product)
    {
        if (_table is not { } table || sex > 1)
            return null;
        var part = LoomSewRules.PieceOf(product).Part;
        if (part >= PartNames.Length || !table.ClosetIndex[sex * PartNames.Length + part].TryGetValue(product, out var index))
            return null;
        return index / ClosetPageRows;
    }

    /// <summary>The set the <paramref name="opening"/>-th list of a session sends.</summary>
    internal static SewSet? SetOf(byte sex, int opening) =>
        _table is { } table && sex <= 1 ? table.Sets[sex][opening % 2] : null;

    private static SewTable Build(bool plusZeroOnly)
    {
        var sets = ImmutableArray.CreateBuilder<ImmutableArray<SewSet>>(2);
        var union = new HashSet<(byte Sex, ushort Key)>();
        foreach (var sex in Sexes)
        {
            var first = new ImmutableArray<SewRow>[LoomWireCodec.Groups];
            var second = new ImmutableArray<SewRow>[LoomWireCodec.Groups];
            for (var part = 0; part < LoomWireCodec.Groups; part++)
            {
                if (part >= PartNames.Length)
                {
                    first[part] = second[part] = [];
                    continue;
                }
                var cells = CellsOf(sex, part, plusZeroOnly);
                first[part] = [.. cells.Take(SetRows)];
                second[part] = cells.Count > SetRows ? [.. cells.Skip(cells.Count - SetRows)] : first[part];
                foreach (var row in first[part].Concat(second[part]))
                    union.Add((sex, row.Key));
            }
            sets.Add([SetFrom("T1", first), SetFrom("T2", second)]);
        }
        var index = ImmutableArray.CreateBuilder<FrozenDictionary<ushort, int>>(2 * PartNames.Length);
        foreach (var sex in Sexes)
            foreach (var part in Parts)
            {
                var list = GearCloset.ListOf(sex, part);
                var positions = new Dictionary<ushort, int>(list.Count);
                for (var position = 0; position < list.Count; position++)
                    positions.TryAdd(list[position], position);
                index.Add(positions.ToFrozenDictionary());
            }
        return new SewTable { Sets = sets.MoveToImmutable(), ClosetIndex = index.MoveToImmutable(), Union = union.Count };
    }

    /// <summary>
    /// The cells of a sex and part: a product visual of a cloth (in the order the recipes first name it) at one +level, ordered by +level,
    /// then by that order.
    /// </summary>
    private static List<SewRow> CellsOf(byte sex, int part, bool plusZeroOnly, HashSet<ushort>? allowed = null)
    {
        var pairs = new Dictionary<(ushort Cloth, uint Visual), int>();
        var cells = new Dictionary<(int Level, int Pair), SewRow>();
        foreach (var recipe in LoomSewRules.All)
        {
            if (recipe.Kind != LoomSewRules.ClothAndBase)
                continue;
            var basePiece = LoomSewRules.PieceOf(recipe.Base);
            if (basePiece.Part != part || basePiece.Sex != sex)
                continue;
            var visual = LoomSewRules.PieceOf(recipe.Product).Visual;
            if (!pairs.TryGetValue((recipe.Material, visual), out var pair))
                pairs.Add((recipe.Material, visual), pair = pairs.Count);
            if (basePiece.DefaultColour != 0 || basePiece.Element != 0 || plusZeroOnly && basePiece.Enhancement != 0)
                continue;
            if (allowed is not null && (!allowed.Contains(recipe.Base) || (recipe.Key >> 3) >= LoomSewWireCodec.BitmapLength)) continue;
            var cell = (basePiece.Enhancement, pair);
            if (!cells.TryGetValue(cell, out var held) || recipe.Base < held.Base)
                cells[cell] = new SewRow(recipe.Key, recipe.Material, recipe.Base, recipe.Product, basePiece.Enhancement);
        }
        return [.. cells.OrderBy(cell => cell.Key.Level).ThenBy(cell => cell.Key.Pair).Select(cell => cell.Value)];
    }

    private static SewSet SetFrom(string name, ImmutableArray<SewRow>[] groups)
    {
        var keys = new Dictionary<ushort, SewRow>();
        foreach (var row in groups.SelectMany(group => group))
            if (row.Key >> 3 >= LoomSewWireCodec.BitmapLength || !keys.TryAdd(row.Key, row))
                throw new InvalidDataException($"House Loom sew: recipe {row.Key} cannot be offered twice or past the bitmap.");
        return new SewSet { Name = name, Groups = [.. groups], Keys = keys.ToFrozenDictionary() };
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom task {SewTask} request {sequence}: refused " +
            $"0x{BlacksmithWireCodec.UnableToProcess:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, BlacksmithWireCodec.UnableToProcess, SewTask));
    }

    private static bool TryRefuseInfo(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom task {InfoTask} request {sequence}: refused " +
            $"0x{CityMainCommands.UnableToProcess:X8} (the recipe view under a furniture menu, as without one).");
        result = GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, InfoTask));
        return true;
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
        var template = HouseLoom.LoomAt(session, character, world, target);
        if (template == 0 || mode != ArmoryWireCodec.InteractionMode)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, $"target 0x{target:X8} mode {mode} is no placed loom of this House");
            return true;
        }
        if (!LoomRules.Loaded || !LoomSewRules.Loaded || SetOf(0, 0) is null || character.Gender > 1 || !GearCraftStore.Supports(repository))
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, !LoomRules.Loaded || !LoomSewRules.Loaded || SetOf(0, 0) is null
                ? "the client's recipe file is not loaded"
                : character.Gender > 1 ? $"gender {character.Gender}" : $"the storage {repository.GetType().Name} keeps no Loom lines");
            return true;
        }
        ushort[][]? owned = null;
        IReadOnlyList<GearCraftLine> saved;
        try
        {
            if (TailorGearStore.Active(repository)) owned = GearCloset.OwnedRows(character, repository, 0);
            saved = GearCraftStore.Of(repository, session.AccountId, session.CharacterId);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, $"the Loom lines were not read ({failure.GetType().Name})");
            return true;
        }
        var opening = state.Openings;
        var set = SetOf(character.Gender, opening)!;
        if (owned is not null)
        {
            var selected = new ImmutableArray<SewRow>[LoomWireCodec.Groups];
            for (var part = 0; part < selected.Length; part++)
            {
                if (part == LoomWireCodec.CapeGroup) { selected[part] = []; continue; }
                var allowed = owned[part].ToHashSet();
                var eligible = CellsOf(character.Gender, part, false, allowed);
                var offset = eligible.Count == 0 ? 0 : (opening % ((eligible.Count + SetRows - 1) / SetRows)) * SetRows;
                selected[part] = [.. eligible.Skip(offset).Take(SetRows)];
            }
            set = SetFrom("Wardrobe", selected);
        }
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new LoomWireCodec.GearRecord[LoomWireCodec.Groups][];
        var marked = new byte[LoomWireCodec.Groups];
        for (var group = 0; group < LoomWireCodec.Groups; group++)
        {
            var rows = set.Groups[group];
            var records = new LoomWireCodec.GearRecord[rows.Length];
            for (var row = 0; row < rows.Length; row++)
            {
                records[row] = GearCrafts.RecordOf(rows[row].Base, null);
                if (marked[group] == 0 && worn[group] != 0 && rows[row].Base == worn[group])
                    marked[group] = (byte)(row + 1);
            }
            groups[group] = records;
        }
        var cloths = new (ushort Item, int Held)[LoomSewRules.LastCloth - LoomSewRules.FirstCloth + 1];
        for (var index = 0; index < cloths.Length; index++)
            cloths[index] = ((ushort)(LoomSewRules.FirstCloth + index), ClothHeld);
        var ore = economy.QuantityOf(LoomRules.Ore);
        if (OreSupply.Infinite) ore = OreSupply.Held;
        var tier = LoomRules.TierOf(template, HouseLoomFurniture.MastersTier);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        var reply = LoomSewWireCodec.BuildSewList(sequence, groups, marked, set.Keys.Keys, cloths, ore, economy.Gold,
            new ForgeWireCodec.Profile(HouseLoom.Technology, HouseLoom.CraftingSkill, 0, HouseLoom.TechnologyBonus, tier, HouseLoom.Offset), nonce);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, template, sequence, nonce, set, worn, saved.ToDictionary(line => line.CatalogId),
            cloths.ToDictionary(cloth => cloth.Item, cloth => cloth.Held), ore);
        state.Openings = opening + 1;
        result = GameProtocolResult.One(reply);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom 0x{target:X8} (template {template}, tier {tier}) task {SewTask} list " +
            $"{set.Name}: {string.Join(",", set.Groups.Select(group => group.Length))} base rows, worn rows {string.Join(",", marked)}, gold " +
            $"{economy.Gold}, Ore {ore}, cloths {LoomSewRules.FirstCloth}..{LoomSewRules.LastCloth} at {ClothHeld}, {set.Keys.Count} recipes " +
            $"of sex {character.Gender}.");
        return true;
    }

    private static bool TrySew(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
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
        if (!LoomSewWireCodec.TryParseSewAction(packet, out var action) || action.Task != SewTask || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence || action.I != 0 || action.J != unchecked((uint)list.Sequence) ||
            action.K != 0 || action.L != list.Nonce || action.Kind != LoomSewWireCodec.ClothKind)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (HouseLoom.LoomAt(session, character, world, list.Target) != list.Template)
        {
            result = Refusal($"the loom at 0x{list.Target:X8} is gone");
            return true;
        }
        if (action.Group >= LoomWireCodec.CapeGroup)
        {
            result = Refusal($"group {action.Group} is not head, torso, arms or legs");
            return true;
        }
        if (action.Position >= list.Set.Groups[action.Group].Length)
        {
            result = Refusal($"position {action.Position} of group {action.Group} not issued");
            return true;
        }
        var row = list.Set.Groups[action.Group][action.Position];
        if (!LoomSewRules.TryGet(action.Key, out var recipe))
        {
            result = Refusal($"recipe {action.Key} is not in the client's table");
            return true;
        }
        if (recipe.Kind != LoomSewRules.ClothAndBase)
        {
            result = Refusal($"recipe {action.Key} is of kind {recipe.Kind}, not a cloth and a base piece");
            return true;
        }
        if (!list.Set.Keys.ContainsKey(action.Key))
        {
            result = Refusal($"recipe {action.Key} was not issued");
            return true;
        }
        if (recipe.Base != row.Base)
        {
            result = Refusal($"recipe {action.Key} sews gear {recipe.Base}, not the row's gear {row.Base}");
            return true;
        }
        if (!list.Cloths.TryGetValue(recipe.Material, out var held) || held < 1)
        {
            result = Refusal($"cloth {recipe.Material} not issued");
            return true;
        }
        if (row.Base == list.Worn[action.Group])
        {
            result = Refusal($"gear {row.Base} is worn (row flag 0x04)");
            return true;
        }
        var baseLevel = LoomRules.EnhancementOf(row.Base);
        var ore = OreOf(row.Base);
        if (list.Ore < ore)
        {
            result = Refusal($"{ore} Ore needed for +{baseLevel}, {list.Ore} held");
            return true;
        }

        var owns = TailorGearStore.Active(repository);
        if (owns && !HasRoom(session, repository, character, recipe.Product))
        {
            result = Refusal($"no room for gear {recipe.Product}");
            return true;
        }

        var tier = LoomRules.TierOf(list.Template, HouseLoomFurniture.MastersTier);
        var rate = RateOf(HouseLoom.CraftingSkill, HouseLoom.Technology, recipe.Product, tier);
        var roll = Roll(RollRange);
        var success = roll < rate;
        var kept = !success && Roll(RollRange) < KeptChance;
        var outcome = success ? LoomSewWireCodec.Success : kept ? LoomSewWireCodec.ClothKept : LoomSewWireCodec.ClothUsed;
        // The attempt's charge: the Ore always, the cloth on outcomes 1 and 2 (7:1056); then what the supplies leave out.
        var items = new List<ItemStack> { new(LoomRules.Ore, ore) };
        if (!kept)
            items.Add(new ItemStack(recipe.Material, 1));
        var clothUsed = items.Exists(item => item.ItemId == recipe.Material);
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        if (Rule == LoomSewTestingRule.InfiniteCloth)
            items.RemoveAll(item => item.ItemId == recipe.Material);
        var expected = list.Lines.GetValueOrDefault(recipe.Product);
        GearCraftResult? stored = null;
        if (items.Count > 0)
        {
            try
            {
                stored = Charge(repository, session.AccountId, session.CharacterId, list.CharacterCreatedAt, recipe.Product, expected, null, items);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
            {
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom sew save failed ({exception.GetType().Name}); nothing changed.");
                result = Refusal("save failed; nothing changed");
                return true;
            }
            if (stored.Outcome != GearCraftOutcome.Applied)
            {
                result = Refusal($"{stored.Outcome}: {string.Join(", ", items.Select(item => $"{item.Quantity} of {item.ItemId}"))} for gear {recipe.Product}");
                return true;
            }
        }
        if (success && owns && !KeepProduct(session, repository, character, recipe.Product))
        {
            result = Refusal($"gear {recipe.Product} was not saved");
            return true;
        }
        var record = success ? GearCrafts.RecordOf(recipe.Product, expected) with { Colour = 0 } : GearCrafts.RecordOf(row.Base, null);
        if (success)
            state.Sewn = (character.Id, character.Gender, recipe.Product);
        result = GameProtocolResult.One(LoomWireCodec.BuildResult(action.Sequence, SewTask, outcome, ore, 0, HouseLoom.CraftingSkill, record));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom sew: gear {row.Base}+{baseLevel} -> {recipe.Product} with cloth {recipe.Material}, " +
            $"rate {rate}% (roll {roll}, tier {tier}): outcome {outcome} {(success ? "success" : "failure")}, cloth " +
            (clothUsed ? Rule == LoomSewTestingRule.InfiniteCloth ? "used (infinite)" : "used" : "kept") +
            $", -{ore} Ore ({(OreSupply.Infinite ? "infinite" : stored?.Economy is { } economy ? $"now {economy.QuantityOf(LoomRules.Ore)}" : "kept")})" +
            (success && owns ? ", the product owned." : stored is null ? ", nothing written." : "."));
        return true;
    }

    /// <summary>Whether the product fits among the owned pieces of its part: it is one of them, or the part holds fewer than 90.</summary>
    private static bool HasRoom(GameSessionContext session, IGameRepository repository, Character character, ushort product)
    {
        try
        {
            var pieces = TailorGearStore.Groups(repository, character, GearCloset.Catalog)[LoomSewRules.PieceOf(product).Part];
            return pieces.Length < GearSlots.Capacity || Array.IndexOf(pieces, product) >= 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom sew: the owned gear was not read ({exception.GetType().Name}); nothing changed.");
            return false;
        }
    }

    /// <summary>The product of a success becomes an owned piece; false when the storage did not keep it.</summary>
    private static bool KeepProduct(GameSessionContext session, IGameRepository repository, Character character, ushort product)
    {
        try
        {
            var kept = TailorGearStore.Keep(repository, CharacterProgressIdentity.Of(character), product, GearCloset.Catalog).Status;
            if (kept is TailorGearStore.Outcome.Bought or TailorGearStore.Outcome.AlreadyOwned)
                return true;
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom sew: gear {product} was not kept ({kept}).");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom sew: gear {product} was not kept ({exception.GetType().Name}).");
        }
        return false;
    }

    /// <summary>The one store call of an attempt (one save or transaction).</summary>
    private static GearCraftResult Charge(IGameRepository repository, int account, int character, DateTimeOffset createdAt, ushort catalogId,
        GearCraftLine? expected, GearCraftLine? updated, IReadOnlyList<ItemStack> taken)
    {
        Interlocked.Increment(ref _storeCalls);
        return GearCraftStore.Apply(repository, account, character, createdAt, catalogId, expected, updated, taken);
    }

    /// <summary>
    /// The client's rate of a sew: the product's +level, the crafter's skill and Technology, the loom's tier; no ⅓ at home.
    /// </summary>
    internal static int RateOf(int skill, int technology, ushort product, byte tier) =>
        LoomRules.ShownPercent(LoomDyeRules.DyeRate(skill, technology, LoomRules.EnhancementOf(product), tier, communal: false), 0);

    /// <summary>The Ore of a sew: the base's +level, at least 1.</summary>
    internal static int OreOf(ushort baseId) => LoomDyeRules.OreForDye(LoomRules.EnhancementOf(baseId));
}
