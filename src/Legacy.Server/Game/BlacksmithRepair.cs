using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class BlacksmithRepair
{
    /// <summary>The least gem and Ore held byte under Free: weapon level 6, the panel's largest need.</summary>
    public const byte FreeHeld = 6;

    /// <summary>Repair Temper gold by rank, Military 0.</summary>
    private static readonly long[] TemperGold = [30, 90, 190, 480, 720, 1690];

    /// <summary>Elemental Repair gold by rank.</summary>
    private static readonly long[] ElementalGold = [0, 0, 0, 0, 250, 500];

    private sealed record IssuedRow(WeaponInstance Saved, ArmoryRosterEntry Shown, long Price);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, ushort Task, int Sequence, IReadOnlyDictionary<byte, IssuedRow> Rows);

    private sealed class RepairSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, RepairSession> Sessions = new();

    /// <summary>The retail gold of a row: Repair Temper and Elemental Repair by rank, Max Temper Repair 0.</summary>
    public static long RetailPrice(ushort task, byte rank)
    {
        if (rank > 5)
            throw new ArgumentOutOfRangeException(nameof(rank));
        return task switch
        {
            BlacksmithRepairWireCodec.RepairTemperTask => TemperGold[rank],
            BlacksmithRepairWireCodec.ElementalRepairTask => ElementalGold[rank],
            BlacksmithRepairWireCodec.MaxTemperRepairTask => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(task)),
        };
    }

    /// <summary>The row's gold under the cost rule in force.</summary>
    public static long PriceOf(ushort task, byte rank) => BlacksmithCost.Free ? 0 : RetailPrice(task, rank);

    /// <summary>The gems (319) or Ore (320) a repair takes: the weapon level, rank + 1.</summary>
    public static int CountOf(byte rank)
    {
        if (rank > 5)
            throw new ArgumentOutOfRangeException(nameof(rank));
        return rank + 1;
    }

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Sessions.Remove(session);
            return false;
        }
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (!BlacksmithRepairWireCodec.IsRepairTask(task) ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryList(session, packet, world, repository, weapons, task, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryRepair(session, packet, world, repository, task, out result);
        return false;
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, task, CityMarketServices.BlacksmithRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;

        var rows = new Dictionary<byte, IssuedRow>();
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
                rows[token] = new IssuedRow(copy, entry, PriceOf(task, definition.Rank));
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        var ordered = rows.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
        var state = Sessions.GetOrCreateValue(session);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, task, sequence, rows);
        result = GameProtocolResult.One(BlacksmithRepairWireCodec.BuildList(sequence, task, economy.Gold,
            ordered.Select(row => new BlacksmithRepairWireCodec.RepairRow(row.Shown, row.Price)).ToArray(), economy,
            BlacksmithCost.Free ? FreeHeld : (byte)0));
        var elemental = task == BlacksmithRepairWireCodec.ElementalRepairTask;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {task} list: {ordered.Length} weapons, gold " +
            $"{economy.Gold}, " +
            (elemental
                ? $"Ore {economy.QuantityOf(BlacksmithRepairWireCodec.Ore)}, elemental durability " +
                  string.Join("/", ordered.Select(row => row.Shown.Instance.ElementType == 0 ? "-" : $"{row.Shown.Instance.ElementalDurability}"))
                : $"gems {string.Join("/", BlacksmithWireCodec.Gems.Select(gem => $"{gem}:{economy.QuantityOf(gem)}"))}, durability " +
                  string.Join("/", ordered.Select(row => row.Shown.Instance.TemperDurability))) +
            $", gold per row {string.Join("/", ordered.Select(row => row.Price))}" +
            (BlacksmithCost.Free ? " (blacksmithCost free)" : "") +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryRepair(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list || list.Task != task ||
            !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, task, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Repair needs a new list.
        state.List = null;
        GameProtocolResult Refuse(string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith repair request {sequence} task {task}: refused " +
                $"0x{BlacksmithRepairWireCodec.UnableToProcess:X8} ({reason}).");
            return GameProtocolResult.One(BlacksmithRepairWireCodec.BuildRefusal(task, sequence, BlacksmithRepairWireCodec.UnableToProcess));
        }
        GameProtocolResult Fail(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith repair request {sequence} task {task}: failed {code} ({reason}).");
            return GameProtocolResult.One(BlacksmithRepairWireCodec.BuildFailure(sequence, code));
        }
        if (!BlacksmithRepairWireCodec.TryParseAction(packet, task, out var action) || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence)
        {
            result = Refuse("malformed, foreign or replayed request");
            return true;
        }
        var maxRepair = task == BlacksmithRepairWireCodec.MaxTemperRepairTask;
        if (!list.Rows.TryGetValue(action.Token, out var row))
        {
            result = Refuse($"token {action.Token} not issued");
            return true;
        }
        var elemental = task == BlacksmithRepairWireCodec.ElementalRepairTask;
        if ((maxRepair ? !BlacksmithWireCodec.Jewels.Contains(action.Extra) : action.Extra != 0) ||
            (elemental ? action.Item != BlacksmithRepairWireCodec.Ore : !BlacksmithWireCodec.Gems.Contains(action.Item)))
        {
            result = Refuse($"item {action.Item} / {action.Extra} is not the panel's");
            return true;
        }
        var saved = row.Saved;
        var shown = row.Shown.Instance;
        // The client's filter order: the lock first, then the Chi state (319) or the durability.
        if (saved.IsLocked)
        {
            result = Refuse($"copy #{saved.Id} is locked");
            return true;
        }
        if (maxRepair && !ForgeChiRules.CanMaxRepair(saved, shown))
        {
            result = Refuse("Max Temper Repair needs a damaged or degraded Chi state with temper");
            return true;
        }
        if (!maxRepair && !elemental && saved.ChiLevel != 0)
        {
            result = Refuse($"copy #{saved.Id} is in a Chi state");
            return true;
        }
        if (!maxRepair && (elemental ? shown.ElementalDurability : shown.TemperDurability) == WeaponInstance.MaximumDurability)
        {
            result = Fail(BlacksmithRepairWireCodec.NoNeedToRepair, $"copy #{saved.Id} shows {(elemental ? "Elemental" : "Temper")} Durability 100");
            return true;
        }
        if (elemental && saved.ElementType == 0)
        {
            result = Refuse($"copy #{saved.Id} has no element");
            return true;
        }
        var updated = maxRepair ? ForgeChiRules.Restore(saved) : elemental
            ? saved with { ElementalDurability = WeaponInstance.MaximumDurability }
            : saved with { TemperDurability = WeaponInstance.MaximumDurability };
        var speedSpecial = updated.ChiSpeedBonus > saved.ChiSpeedBonus;
        updated.Validate();
        var rank = row.Shown.Definition.Rank;
        var count = CountOf(rank);
        var items = new List<ItemStack> { new(action.Item, count) };
        if (maxRepair) items.Add(new(action.Extra, 1));
        var retail = new WeaponServiceCharge(RetailPrice(task, rank), 0, items);
        if (OreSupply.Infinite) retail = OreSupply.Without(retail);
        var charge = BlacksmithCost.Free
            ? (maxRepair ? new WeaponServiceCharge(0, 0, [new ItemStack(action.Extra, 1)]) : BlacksmithCost.NoCharge)
            : retail;
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, charge);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith repair save failed ({exception.GetType().Name}); nothing changed.");
            result = Refuse("save failed");
            return true;
        }
        switch (outcome.Outcome)
        {
            case WeaponServiceOutcome.Applied:
                result = GameProtocolResult.One(BlacksmithCost.Free
                    ? BlacksmithRepairWireCodec.BuildResult(action.Sequence, 0, 0, speedSpecial)
                    : BlacksmithRepairWireCodec.BuildResult(action.Sequence, count, retail.Gold, speedSpecial));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith repair: weapon #{saved.Id} catalog {saved.CatalogId} " +
                    (elemental
                        ? $"Elemental Durability {shown.ElementalDurability} (saved {saved.ElementalDurability}) -> 100, "
                        : $"Temper Durability {shown.TemperDurability} (saved {saved.TemperDurability}) -> 100, ") +
                    (BlacksmithCost.Free
                        ? $"blacksmithCost free: 0 taken (the retail price is {retail.Gold} gold and {count} of item {action.Item})."
                        : $"-{retail.Gold} gold and -{count} of item {action.Item} (now gold {outcome.Economy!.Gold})."));
                if (maxRepair) ConsoleLog.Info($"Game[{session.ConnectionId}] Max Temper Repair: weapon #{saved.Id}, Chi restored, " +
                    $"speed +{saved.ChiSpeedBonus}->+{updated.ChiSpeedBonus}, stone {action.Extra} used.");
                if (outcome.ArsenalCopyKept)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                        "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
                return true;
            case WeaponServiceOutcome.InsufficientGold:
                result = Fail(BlacksmithRepairWireCodec.InsufficientGold, $"price {retail.Gold} gold, gold {outcome.Economy?.Gold}");
                return true;
            case WeaponServiceOutcome.NotEnoughItems when maxRepair:
                result = Refuse($"not enough gems or Chi stone {action.Extra}");
                return true;
            case WeaponServiceOutcome.NotEnoughItems when !elemental:
                result = Fail(BlacksmithRepairWireCodec.NotEnoughGems, $"{count} of gem {action.Item} needed");
                return true;
            case WeaponServiceOutcome.NotEnoughItems:
                result = Refuse($"{count} Ore needed");
                return true;
            default:
                result = Refuse(outcome.Outcome.ToString());
                return true;
        }
    }

    /// <summary>The start line of the flag repair of testing.blacksmith.</summary>
    public static string StartLine(BlacksmithTestingRule rule, BlacksmithCostTestingRule cost) =>
        "Blacksmith repair: " + (rule.HasFlag(BlacksmithTestingRule.Repair)
            ? "on (Repair Temper 319 lists every saved copy with its Temper Durability and sets it to 100, for " +
              (cost == BlacksmithCostTestingRule.Free
                  ? "nothing under blacksmithCost free"
                  : "30/90/190/480/720/1690 gold by weapon level and weapon level gems of the chosen kind") +
              "; Elemental Repair 320 does the same for the Elemental Durability of a copy with an element, with Ore " +
              (cost == BlacksmithCostTestingRule.Free ? "" : "and 250/500 gold at levels 5/6 ") +
              "(every elemental row shows 100 under weaponDurability full and wear); Max Temper Repair 457 restores damaged " +
              "or degraded Chi, uses a Chi stone and grants the movement special up to +5; a normal copy at 100 is answered " +
              "'There is no need to repair this weapon.')."
            : "off (every Repair row is refused unchanged).");
}
