using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Communal Loom's Dye and Add Element of the Markets, open while its menu is (<see cref="CityCommunal"/>).</summary>
public static class CityCommunalLoom
{
    /// <summary>The loom tier of the lists: every +level of the catalog at its own rate (a +10 piece is dyed here too).</summary>
    public static byte Tier => LoomRules.MastersAllTier;

    /// <summary>The rolls of an attempt, each of 100, in the House Loom's order.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    /// <summary>The gold of an attempt on a piece of +<paramref name="enhancement"/>: 100·max(1, L).</summary>
    public static long GoldFor(int enhancement) => 100L * Math.Max(1, enhancement);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, ushort Task, int Target, int Sequence, uint Nonce, ushort[][] Rows, ushort[] Worn,
        IReadOnlyDictionary<ushort, GearCraftLine> Lines, IReadOnlyDictionary<ushort, int> Items, int Ore);

    /// <summary>The one list a player has out, of either row; a new list or any action takes its place.</summary>
    private static readonly ConditionalWeakTable<GameSessionContext, IssuedList> Lists = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!CityCommunal.Loom || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository)
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task is not (CityCommunal.DyeTask or CityCommunal.ElementTask))
            return false;
        return (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) switch
        {
            GameOpcode.SceneTaskData => packet.Length == 13 && TryList(session, packet, task, world, repository, out result),
            GameOpcode.SceneTaskAction => TryAttempt(session, packet, task, world, repository, out result),
            _ => false,
        };
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, ushort task, int code, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Loom task {task} request {sequence}: refused 0x{code:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, code, task));
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, ushort task, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        GameProtocolResult Refusal(string reason) =>
            Refuse(session, GameOpcode.SceneTaskData, sequence, task, BlacksmithWireCodec.UnableToProcess, reason);
        Lists.Remove(session);
        if (!CityCommunal.IsOpen(session, target, task) || mode != ArmoryWireCodec.InteractionMode)
        {
            result = Refusal($"target 0x{target:X8} mode {mode} is no open Communal Loom");
            return true;
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;
        if (!LoomRules.Loaded || !LoomDyeRules.Loaded || character.Gender > 1 || !GearCraftStore.Supports(repository))
        {
            result = Refusal(!LoomRules.Loaded || !LoomDyeRules.Loaded ? "the client's gear file is not loaded"
                : character.Gender > 1 ? $"gender {character.Gender}" : $"the storage {repository.GetType().Name} keeps no Loom lines");
            return true;
        }
        IReadOnlyList<GearCraftLine> saved;
        try
        {
            saved = GearCraftStore.Of(repository, session.AccountId, session.CharacterId);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or TimeoutException)
        {
            result = Refusal($"the Loom lines were not read ({failure.GetType().Name})");
            return true;
        }
        var dye = task == CityCommunal.DyeTask;
        var rows = HouseLoom.RowsOf(character);
        if (dye && LoomDyeList.DyeableFirst) rows = LoomDyeList.RowsOf(character, rows);
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new LoomWireCodec.GearRecord[LoomWireCodec.Groups][];
        var marked = new byte[LoomWireCodec.Groups];
        for (var group = 0; group < rows.Length; group++)
        {
            groups[group] = [.. rows[group].Select(id => GearCrafts.RecordOf(id, GearCrafts.LineOf(saved, id)))];
            marked[group] = worn[group] == 0 ? (byte)0 : (byte)(Array.IndexOf(rows[group], worn[group]) + 1);
        }
        var items = (dye ? LoomDyeRules.Dyes : LoomRules.Scrolls).Select(item => (Item: item, Held: economy.QuantityOf(item)))
            .Where(item => item.Held > 0).ToArray();
        if (!dye && LoomScrollSupply.Infinite) items = LoomScrollSupply.Offered();
        var ore = OreSupply.Infinite ? OreSupply.Held : economy.QuantityOf(LoomRules.Ore);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        Lists.AddOrUpdate(session, new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt,
            session.CurrentSceneKey, task, target, sequence, nonce, rows, worn, saved.ToDictionary(line => line.CatalogId),
            items.ToDictionary(item => item.Item, item => item.Held), ore));
        var profile = new ForgeWireCodec.Profile(HouseLoom.Technology, HouseLoom.CraftingSkill, 0, HouseLoom.TechnologyBonus, Tier, HouseLoom.Offset);
        result = GameProtocolResult.One(dye
            ? LoomDyeWireCodec.BuildDyeList(sequence, task, groups, marked, items, ore, economy.Gold, profile, nonce)
            : LoomWireCodec.BuildElementList(sequence, task, groups, marked, items, ore, economy.Gold, profile, nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Loom 0x{target:X8} task {task} list: " +
            $"{string.Join(",", rows.Select(group => group.Length))} gear rows, worn rows {string.Join(",", marked)}, gold {economy.Gold}, " +
            $"Ore {ore}, {(dye ? "dyes" : "scrolls")} {string.Join("/", items.Select(item => $"{item.Item}:{item.Held}"))}, " +
            $"{saved.Count} piece(s) with a Loom line.");
        return true;
    }

    private static bool TryAttempt(GameSessionContext session, ReadOnlySpan<byte> packet, ushort task, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        // The list is single use: every action answers, and a new attempt needs a new list.
        Lists.TryGetValue(session, out var list);
        Lists.Remove(session);
        GameProtocolResult Refusal(string reason) =>
            Refuse(session, GameOpcode.SceneTaskAction, sequence, task, BlacksmithWireCodec.UnableToProcess, reason);
        if (list is null || !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || list.Task != task || !CityCommunal.IsOpen(session, list.Target, task))
        {
            result = Refusal("no list issued at an open Communal Loom");
            return true;
        }
        if (!LoomWireCodec.TryParseAction(packet, out var action) || action.Target != list.Target ||
            action.Mode != ArmoryWireCodec.InteractionMode || action.Sequence <= list.Sequence || action.I != 0 ||
            action.J != unchecked((uint)list.Sequence) || action.K != 0 || action.L != list.Nonce)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (action.Group >= LoomWireCodec.CapeGroup || action.Row >= list.Rows[action.Group].Length || !list.Items.ContainsKey(action.Item))
        {
            result = Refusal($"group {action.Group} row {action.Row} or item {action.Item} not issued");
            return true;
        }
        var id = list.Rows[action.Group][action.Row];
        var expected = list.Lines.GetValueOrDefault(id);
        result = task == CityCommunal.DyeTask
            ? Dye(session, repository, list, action, id, expected, Refusal)
            : AddElement(session, repository, list, action, id, expected, Refusal);
        return true;
    }

    /// <summary>The refusal of an attempt the storage did not apply: too little gold has the client's own code.</summary>
    private static GameProtocolResult NotApplied(GameSessionContext session, LoomWireCodec.Action action, GearCraftOutcome outcome, long gold,
        int ore, ushort id) => Refuse(session, GameOpcode.SceneTaskAction, action.Sequence, action.Task,
            outcome == GearCraftOutcome.InsufficientGold ? BlacksmithWireCodec.InsufficientGold : BlacksmithWireCodec.UnableToProcess,
            $"{outcome}: {gold} gold, {ore} Ore and item {action.Item} for gear {id}");

    private static GameProtocolResult AddElement(GameSessionContext session, IGameRepository repository, IssuedList list,
        LoomWireCodec.Action action, ushort id, GearCraftLine? expected, Func<string, GameProtocolResult> refusal)
    {
        var before = GearCrafts.StateOf(id, expected);
        if (!LoomRules.TryAddGearElement(before.ElementType, before.ElementLevel, action.Item, out var type, out var level))
            return refusal($"gear {id} {ForgeRules.ElementName(before.ElementType)} {before.ElementLevel} with scroll {action.Item}");
        var ore = LoomRules.OreForElement(level);
        if (list.Ore < ore)
            return refusal($"{ore} Ore needed for level {level}, {list.Ore} held");
        var enhancement = LoomRules.EnhancementOf(id);
        var gold = GoldFor(enhancement);
        var rate = LoomRules.ShownPercent(LoomRules.ElementRate(HouseLoom.CraftingSkill, HouseLoom.Technology, level, enhancement, Tier,
            communal: true), (int)HouseLoom.Offset);
        var roll = Roll(HouseLoom.RollRange);
        var success = roll < rate;
        var special = success && before.Bars < GearCraftLine.MaximumBars && Roll(HouseLoom.RollRange) < HouseLoom.SpecialChance;
        var kept = !success && Roll(HouseLoom.RollRange) < HouseLoom.ScrollKeptChance;
        var updated = success
            ? before with { ElementType = type, ElementLevel = level, Bars = checked((byte)(before.Bars + (special ? 1 : 0))) }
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
                updated, items, gold);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Communal Loom save failed ({exception.GetType().Name}); nothing changed.");
            return refusal("save failed");
        }
        if (outcome.Outcome != GearCraftOutcome.Applied)
            return NotApplied(session, action, outcome.Outcome, gold, ore, id);
        var after = updated ?? before;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Loom add element: gear {id}+{enhancement} " +
            $"{ForgeRules.ElementName(before.ElementType)} {before.ElementLevel} -> {ForgeRules.ElementName(after.ElementType)} " +
            $"{after.ElementLevel} with scroll {action.Item}, rate {rate}% (roll {roll}): {(success ? "success" : "failure")}, special " +
            $"{(special ? "yes" : "no")} (bars {after.Bars}), scroll {(kept ? "kept" : "used")}, -{gold} gold (now {outcome.Economy!.Gold}), " +
            $"-{ore} Ore (now {outcome.Economy.QuantityOf(LoomRules.Ore)}).");
        return GameProtocolResult.One(LoomWireCodec.BuildResult(action.Sequence, action.Task,
            success ? (special ? 0u : 1u) : (kept ? 3u : 2u), ore, gold, HouseLoom.CraftingSkill, GearCrafts.RecordOf(id, updated ?? expected)));
    }

    private static GameProtocolResult Dye(GameSessionContext session, IGameRepository repository, IssuedList list,
        LoomWireCodec.Action action, ushort id, GearCraftLine? expected, Func<string, GameProtocolResult> refusal)
    {
        if (id == list.Worn[action.Group])
            return refusal($"gear {id} is worn (row flag 0x04)");
        if (!LoomDyeRules.Dyeable(id))
            return refusal($"gear {id} has a set colour (catalog byte 40, row flag 0x10)");
        var before = GearCrafts.StateOf(id, expected);
        var colour = LoomDyeRules.DyeColour(action.Item);
        if (colour == before.Colour)
            return refusal($"gear {id} already has {LoomDyeRules.ColourName(colour)}");
        var enhancement = LoomRules.EnhancementOf(id);
        var ore = LoomDyeRules.OreForDye(enhancement);
        if (list.Ore < ore)
            return refusal($"{ore} Ore needed for +{enhancement}, {list.Ore} held");
        var gold = GoldFor(enhancement);
        var rate = LoomRules.ShownPercent(LoomDyeRules.DyeRate(HouseLoom.CraftingSkill, HouseLoom.Technology, enhancement, Tier,
            communal: true), (int)HouseLoom.Offset);
        var roll = Roll(HouseLoomDye.RollRange);
        var success = roll < rate;
        // The House Loom's roll of a kept dye: here the colour stays and the dye is used (outcome 2, 7:898).
        var unchanged = !success && Roll(HouseLoomDye.RollRange) < HouseLoomDye.KeptChance;
        var turned = !success && !unchanged ? LoomDyeRules.UnexpectedColour(before.Colour, colour, Roll(HouseLoomDye.RollRange)) : (byte)0;
        var concentrated = !success && !unchanged && action.Item != LoomDyeRules.ConcentratedDye &&
            Roll(HouseLoomDye.RollRange) < (before.Colour != 0 ? HouseLoomDye.ConcentratedChanceDyed : HouseLoomDye.ConcentratedChance);
        var updated = success ? before with { Colour = colour } : unchanged ? null : before with { Colour = turned };
        updated?.Validate();
        var items = new List<ItemStack> { new(LoomRules.Ore, ore), new(action.Item, 1) };
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        GearDyeResult outcome;
        try
        {
            outcome = GearDyeStore.Apply(repository, session.AccountId, session.CharacterId, list.CharacterCreatedAt, id, expected,
                updated, items, concentrated ? LoomDyeRules.ConcentratedDye : (ushort)0, gold);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Communal Loom save failed ({exception.GetType().Name}); nothing changed.");
            return refusal("save failed");
        }
        if (outcome.Outcome != GearCraftOutcome.Applied)
            return NotApplied(session, action, outcome.Outcome, gold, ore, id);
        if (updated is not null)
            GearColours.Remember(session.CharacterId, list.CharacterCreatedAt, id, updated.Colour);
        var code = success ? LoomDyeWireCodec.Success : unchanged ? LoomDyeWireCodec.KeptDye
            : outcome.Granted ? LoomDyeWireCodec.ConcentratedDye : LoomDyeWireCodec.UnexpectedColour;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Loom dye: gear {id}+{enhancement} {LoomDyeRules.ColourName(before.Colour)} -> " +
            $"{LoomDyeRules.ColourName((updated ?? before).Colour)} with dye {action.Item}, rate {rate}% (roll {roll}): outcome {code}, " +
            $"-{gold} gold (now {outcome.Economy!.Gold}), -{ore} Ore (now {outcome.Economy.QuantityOf(LoomRules.Ore)}).");
        return GameProtocolResult.One(LoomDyeWireCodec.BuildDyeResult(action.Sequence, action.Task, code, ore, gold, HouseLoom.CraftingSkill,
            GearCrafts.RecordOf(id, updated ?? expected)));
    }
}
