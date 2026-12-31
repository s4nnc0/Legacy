using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House Loom's Dye (<see cref="LoomTestingRule.ElementDye"/>).</summary>
public static class HouseLoomDye
{
    /// <summary>A failed dye keeps the dye and the colour (outcome 2) when the roll of 100 is below this.</summary>
    public const int KeptChance = 50;

    /// <summary>A failed Powdered or Liquid Dye with a lost dye gives a Concentrated Dye below these rolls of 100.</summary>
    public const int ConcentratedChance = 20, ConcentratedChanceDyed = 40;

    public const int RollRange = 100;

    /// <summary>Actual success percent.</summary>
    public static int? SuccessPercent { get; set; } = 100;

    /// <summary>The offset of the list, which the client adds to the rate it shows: the highest shown rate, or the native one's.</summary>
    private static uint ShownOffset => SuccessPercent is null ? HouseLoom.Offset : ForgeChiRules.ClientGrowthOffset;

    private static readonly ushort[] DyeMenu = [LoomDyeRules.DyeTask, LoomWireCodec.ElementTask];

    /// <summary>The rolls: success (below the shown rate), dye kept, the unexpected colour and the Concentrated Dye.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    /// <summary>Dye is on (testing.loom elementDye).</summary>
    public static bool On => HouseLoom.Rule == LoomTestingRule.ElementDye;

    /// <summary>The start line of the Dye of testing.loom.</summary>
    public static string StartLine(LoomTestingRule rule) =>
        $"House Loom dye: {rule} (" + (rule != LoomTestingRule.ElementDye
            ? "a House Loom offers no Dye"
            : "a placed loom's menu is Dye, Add Element; Dye: head, torso, arms and legs pieces that are not worn and not of a set " +
              "colour (catalog byte 40), Powdered Dye, Liquid Dye and Concentrated Dye (colours 1, 2, 3), the Ore of the piece's " +
              $"+level (at least 1) on every attempt, no gold, actual success {SuccessPercent?.ToString() ?? "native"}%; when using the native rate a failure keeps the dye in " +
              $"{KeptChance} of {RollRange}, else the dye is used and the piece turns another colour, and a failed Powdered or Liquid " +
              $"Dye gives a Concentrated Dye in {ConcentratedChance} of {RollRange} ({ConcentratedChanceDyed} on a dyed piece); " +
              (LoomDyeRules.Loaded
                  ? $"{LoomDyeRules.FixedColourPieces} of {LoomDyeRules.Pieces} gear pieces of a set colour from the client's gear file"
                  : "the client's gear file is not loaded: every list is refused")) + ").";

    /// <summary>The menu of a placed piece of furniture: Dye and Add Element for a loom under elementDye, else null.</summary>
    public static IReadOnlyList<ushort>? RowsFor(int template) =>
        On && LoomRules.IsLoom(template) ? DyeMenu : null;

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Template, int Sequence, uint Nonce, ushort[][] Rows, ushort[] Worn,
        IReadOnlyDictionary<ushort, GearCraftLine> Lines, IReadOnlyDictionary<ushort, int> Dyes, int Ore);

    private sealed class DyeSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, DyeSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!On || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not ICharacterEconomyRepository)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != LoomDyeRules.DyeTask)
            return false;
        if (opcode == GameOpcode.SceneTaskData)
            return packet.Length == 13 && TryList(session, packet, world, repository, out result);
        return TryDye(session, packet, world, repository, out result);
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom task {LoomDyeRules.DyeTask} request {sequence}: refused " +
            $"0x{BlacksmithWireCodec.UnableToProcess:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, BlacksmithWireCodec.UnableToProcess,
            LoomDyeRules.DyeTask));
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
        if (!LoomRules.Loaded || !LoomDyeRules.Loaded || character.Gender > 1 || !GearCraftStore.Supports(repository))
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, LoomRules.Loaded && LoomDyeRules.Loaded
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
        if (LoomDyeList.DyeableFirst) rows = LoomDyeList.RowsOf(character, rows, TailorGearStore.Active(repository));
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new LoomWireCodec.GearRecord[LoomWireCodec.Groups][];
        var marked = new byte[LoomWireCodec.Groups];
        for (var group = 0; group < rows.Length; group++)
        {
            groups[group] = [.. rows[group].Select(id => GearCrafts.RecordOf(id, GearCrafts.LineOf(saved, id)))];
            marked[group] = worn[group] == 0 ? (byte)0 : (byte)(Array.IndexOf(rows[group], worn[group]) + 1);
        }
        var dyes = LoomDyeRules.Dyes.Select(item => (Item: item, Held: economy.QuantityOf(item))).Where(item => item.Held > 0).ToArray();
        var ore = economy.QuantityOf(LoomRules.Ore);
        if (OreSupply.Infinite) ore = OreSupply.Held;
        var tier = LoomRules.TierOf(template, HouseLoomFurniture.MastersTier);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, template, sequence, nonce, rows, worn, saved.ToDictionary(line => line.CatalogId),
            dyes.ToDictionary(item => item.Item, item => item.Held), ore);
        result = GameProtocolResult.One(LoomDyeWireCodec.BuildDyeList(sequence, groups, marked, dyes, ore, economy.Gold,
            new ForgeWireCodec.Profile(HouseLoom.Technology, HouseLoom.CraftingSkill, 0, HouseLoom.TechnologyBonus, tier, ShownOffset), nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom 0x{target:X8} (template {template}, tier {tier}) task {LoomDyeRules.DyeTask} " +
            $"list: {string.Join(",", rows.Select(group => group.Length))} gear rows, worn rows {string.Join(",", marked)}, gold " +
            $"{economy.Gold}, Ore {ore}, dyes " + string.Join("/", LoomDyeRules.Dyes.Select(item => $"{item}:{economy.QuantityOf(item)}")) +
            $", {saved.Count(line => line.Colour != 0)} dyed piece(s).");
        return true;
    }

    private static bool TryDye(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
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
        if (!LoomWireCodec.TryParseAction(packet, out var action) || action.Task != LoomDyeRules.DyeTask || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence || action.I != 0 || action.J != unchecked((uint)list.Sequence) ||
            action.K != 0 || action.L != list.Nonce)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (HouseLoom.LoomAt(session, character, world, list.Target) != list.Template)
        {
            result = Refusal($"the loom at 0x{list.Target:X8} is gone");
            return true;
        }
        if (action.Group >= LoomWireCodec.CapeGroup || action.Row >= list.Rows[action.Group].Length ||
            !list.Dyes.TryGetValue(action.Item, out var held) || held < 1)
        {
            result = Refusal($"group {action.Group} row {action.Row} or dye {action.Item} not issued");
            return true;
        }
        var id = list.Rows[action.Group][action.Row];
        if (id == list.Worn[action.Group])
        {
            result = Refusal($"gear {id} is worn (row flag 0x04)");
            return true;
        }
        if (!LoomDyeRules.Dyeable(id))
        {
            result = Refusal($"gear {id} has a set colour (catalog byte 40, row flag 0x10)");
            return true;
        }
        var expected = list.Lines.GetValueOrDefault(id);
        var before = GearCrafts.StateOf(id, expected);
        var colour = LoomDyeRules.DyeColour(action.Item);
        if (colour == before.Colour)
        {
            result = Refusal($"gear {id} already has {LoomDyeRules.ColourName(colour)}");
            return true;
        }
        var enhancement = LoomRules.EnhancementOf(id);
        var ore = LoomDyeRules.OreForDye(enhancement);
        if (list.Ore < ore)
        {
            result = Refusal($"{ore} Ore needed for +{enhancement}, {list.Ore} held");
            return true;
        }

        var tier = LoomRules.TierOf(list.Template, HouseLoomFurniture.MastersTier);
        var rate = SuccessPercent ?? LoomRules.ShownPercent(LoomDyeRules.DyeRate(HouseLoom.CraftingSkill, HouseLoom.Technology, enhancement, tier,
            communal: false), (int)HouseLoom.Offset);
        var roll = Roll(RollRange);
        var success = roll < rate;
        var kept = !success && Roll(RollRange) < KeptChance;
        var turned = !success && !kept ? LoomDyeRules.UnexpectedColour(before.Colour, colour, Roll(RollRange)) : (byte)0;
        var concentrated = !success && !kept && action.Item != LoomDyeRules.ConcentratedDye &&
            Roll(RollRange) < (before.Colour != 0 ? ConcentratedChanceDyed : ConcentratedChance);
        var updated = success ? before with { Colour = colour } : kept ? null : before with { Colour = turned };
        updated?.Validate();
        var items = new List<ItemStack> { new(LoomRules.Ore, ore) };
        if (!kept)
            items.Add(new ItemStack(action.Item, 1));
        if (OreSupply.Infinite) OreSupply.LeaveOut(items);
        GearDyeResult outcome;
        try
        {
            outcome = GearDyeStore.Apply(repository, session.AccountId, session.CharacterId, list.CharacterCreatedAt, id, expected,
                updated, items, concentrated ? LoomDyeRules.ConcentratedDye : (ushort)0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom dye save failed ({exception.GetType().Name}); nothing changed.");
            result = Refusal("save failed");
            return true;
        }
        if (outcome.Outcome != GearCraftOutcome.Applied)
        {
            result = Refusal($"{outcome.Outcome}: {ore} Ore and dye {action.Item} for gear {id}");
            return true;
        }
        if (updated is not null)
            GearColours.Remember(session.CharacterId, list.CharacterCreatedAt, id, updated.Colour);
        var after = updated ?? before;
        var code = success ? LoomDyeWireCodec.Success : kept ? LoomDyeWireCodec.KeptDye
            : outcome.Granted ? LoomDyeWireCodec.ConcentratedDye : LoomDyeWireCodec.UnexpectedColour;
        result = GameProtocolResult.One(LoomDyeWireCodec.BuildDyeResult(action.Sequence, code, ore, HouseLoom.CraftingSkill,
            GearCrafts.RecordOf(id, updated ?? expected)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom dye: gear {id}+{enhancement} {LoomDyeRules.ColourName(before.Colour)} -> " +
            $"{LoomDyeRules.ColourName(after.Colour)} with dye {action.Item}, rate {rate}% (roll {roll}, tier {tier}): outcome {code} " +
            (success ? "success" : kept ? "failure, dye kept" : outcome.Granted ? "failure, dye used, a Concentrated Dye given"
                : concentrated ? "failure, dye used (no room for a Concentrated Dye)" : "failure, dye used") +
            $", -{ore} Ore (now {outcome.Economy!.QuantityOf(LoomRules.Ore)}).");
        return true;
    }
}
