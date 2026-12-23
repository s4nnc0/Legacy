using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class BlacksmithModify
{
    /// <summary>C u32 of the 229 list under Free.</summary>
    public const uint FreeDivisorC = int.MaxValue;

    /// <summary>The least gem held byte under Free: Increase Value's 10 of one gem, the panel's largest need.</summary>
    public const byte FreeGemsHeld = 10;

    private sealed record IssuedRow(WeaponInstance Saved, ArmoryRosterEntry Shown);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, ushort Task, int Sequence, IReadOnlyDictionary<byte, IssuedRow> Rows);

    private sealed class ModifySession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, ModifySession> Sessions = new();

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
        if (task is not (BlacksmithModifyWireCodec.DetailedTask or BlacksmithModifyWireCodec.SimpleTask) ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryList(session, packet, world, repository, weapons, task, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryModify(session, packet, world, repository, task, out result);
        return false;
    }

    /// <summary>The copy after an Emblem or Max Temper modification, or null and the reason it is refused.</summary>
    public static WeaponInstance? Modified(WeaponInstance saved, uint kind, uint option, out string reason)
    {
        ArgumentNullException.ThrowIfNull(saved);
        reason = "";
        if (kind == BlacksmithModifyWireCodec.KindEmblem && option < BlacksmithModifyWireCodec.FirstEmblem6Option)
        {
            if (saved.Emblem1Override == option)
            {
                reason = $"Emblem 1 is already {option}";
                return null;
            }
            return saved with
            {
                Emblem1Override = (byte)option,
                EmblemModificationFlags = (byte)(saved.EmblemModificationFlags | BlacksmithModifyWireCodec.Emblem1Flag),
            };
        }
        if (kind == BlacksmithModifyWireCodec.KindEmblem && option <= BlacksmithModifyWireCodec.LastEmblemOption)
        {
            var emblem = (byte)(option - BlacksmithModifyWireCodec.FirstEmblem6Option);
            if (saved.Emblem6Override == emblem)
            {
                reason = $"Emblem 6 is already {emblem}";
                return null;
            }
            return saved with
            {
                Emblem6Override = emblem,
                EmblemModificationFlags = (byte)(saved.EmblemModificationFlags | BlacksmithModifyWireCodec.Emblem6Flag),
            };
        }
        if (kind == BlacksmithModifyWireCodec.KindMaxTemper && option == BlacksmithModifyWireCodec.MaxTemperOption &&
            saved.MaximumTemperCapacity < byte.MaxValue)
            return saved with { MaximumTemperCapacity = (byte)(saved.MaximumTemperCapacity + 1) };
        reason = kind switch
        {
            BlacksmithModifyWireCodec.KindBasic => $"kind 0 option {option}: Basic Value is not answered yet",
            BlacksmithModifyWireCodec.KindIncrease => $"kind 1 option {option}: Increase Value is not answered yet",
            _ => $"kind {kind} option {option}",
        };
        return null;
    }

    /// <summary>The retail charge of a modification: 229 gold, 228 Legacy Points, and the kind's gems of each of the five.</summary>
    public static WeaponServiceCharge RetailCharge(ushort task, byte rank, uint kind)
    {
        var points = BlacksmithModifyWireCodec.PointsOf(kind);
        var gems = BlacksmithModifyWireCodec.GemsOfEach(kind);
        var items = BlacksmithWireCodec.Gems.Select(gem => new ItemStack(gem, gems)).ToArray();
        return task == BlacksmithModifyWireCodec.SimpleTask
            ? new WeaponServiceCharge(BlacksmithModifyWireCodec.SimplePrice(rank, points, 0, 0), 0, items)
            : new WeaponServiceCharge(0, BlacksmithModifyWireCodec.DetailedPrice(rank, points), items);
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
                var entry = new ArmoryRosterEntry(BlacksmithEmblemPoints.ForModifyList(
                    WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(copy))), shown);
                var token = BlacksmithWireCodec.TokenFor(rows.Count);
                ArmoryWireCodec.BuildRecord(token, entry);
                rows[token] = new IssuedRow(copy, entry);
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
        var simple = task == BlacksmithModifyWireCodec.SimpleTask;
        var purse = simple ? economy.Gold : economy.LegacyPoints;
        var c = simple && BlacksmithCost.Free ? FreeDivisorC : 0u;
        result = GameProtocolResult.One(BlacksmithModifyWireCodec.BuildList(sequence, task, purse, 0, c,
            ordered.Select(row => row.Shown).ToArray(), economy, BlacksmithCost.Free ? FreeGemsHeld : (byte)0));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {task} list: {ordered.Length} weapons, " +
            (simple ? $"gold {economy.Gold}" : $"Legacy Points {economy.LegacyPoints}") +
            $", gems {string.Join("/", BlacksmithWireCodec.Gems.Select(gem => $"{gem}:{economy.QuantityOf(gem)}"))}, modifications " +
            string.Join("/", ordered.Select(row => $"{row.Saved.UsedModificationPoints}:{WeaponUsageRule.EarnedModificationPoints(row.Saved)}")) +
            (BlacksmithCost.Free ? " (blacksmithCost free)" : "") +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryModify(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list || list.Task != task ||
            !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, task, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Modify needs a new list.
        state.List = null;
        GameProtocolResult Refuse(string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith modify request {sequence} task {task}: refused " +
                $"0x{BlacksmithModifyWireCodec.UnableToProcess:X8} ({reason}).");
            return GameProtocolResult.One(BlacksmithModifyWireCodec.BuildRefusal(task, sequence, BlacksmithModifyWireCodec.UnableToProcess));
        }
        GameProtocolResult Fail(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith modify request {sequence} task {task}: failed {code} ({reason}).");
            return GameProtocolResult.One(BlacksmithModifyWireCodec.BuildFailure(task, sequence, code));
        }
        if (!BlacksmithModifyWireCodec.TryParseAction(packet, task, out var action) || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence || action.OptionByte != (byte)action.Option)
        {
            result = Refuse("malformed, foreign or replayed request");
            return true;
        }
        if (!list.Rows.TryGetValue(action.Token, out var row))
        {
            result = Refuse($"token {action.Token} not issued");
            return true;
        }
        var saved = row.Saved;
        // The client's filter order: the lock first, then the points.
        if (saved.IsLocked)
        {
            result = Refuse($"copy #{saved.Id} is locked");
            return true;
        }
        // testing.progression retail: Basic and Increase Value as the client's type menu offers them (Game.Scenario.RetailBlacksmith).
        if (ProgressionRules.Retail && action.Kind is BlacksmithModifyWireCodec.KindBasic or BlacksmithModifyWireCodec.KindIncrease) { result = BlacksmithModifyValues.Apply(session, repository, task, action, saved, row.Shown, list.CharacterCreatedAt, Refuse, Fail); return true; }
        if (BlacksmithModifyValues.Answers(action.Kind))
        {
            result = BlacksmithModifyValues.Apply(session, repository, task, action, saved, row.Shown, list.CharacterCreatedAt, Refuse, Fail);
            return true;
        }
        var changed = Modified(saved, action.Kind, action.Option, out var reason);
        if (changed is null)
        {
            result = Refuse(reason);
            return true;
        }
        var points = BlacksmithModifyWireCodec.PointsOf(action.Kind);
        var earned = Math.Min(WeaponUsageRule.EarnedModificationPoints(saved), WeaponInstance.MaximumUsedModificationPoints);
        if (!BlacksmithEmblemPoints.IgnoresPointRequirement(action.Kind) && saved.UsedModificationPoints + points > earned)
        {
            result = Fail(BlacksmithModifyWireCodec.NotEnoughModifications,
                $"copy #{saved.Id} uses {saved.UsedModificationPoints} of {earned} modification points, {points} more needed");
            return true;
        }
        var used = BlacksmithEmblemPoints.Keeps(action.Kind) ? saved.UsedModificationPoints : (byte)(saved.UsedModificationPoints + points);
        WeaponInstance updated;
        try
        {
            updated = (changed with { UsedModificationPoints = used, Usage = WeaponUsageRule.SavedUsageFor(saved, used) }).Validate();
        }
        catch (InvalidDataException exception)
        {
            result = Refuse($"copy #{saved.Id}: {exception.Message}");
            return true;
        }
        var rank = row.Shown.Definition.Rank;
        var retail = RetailCharge(task, rank, action.Kind);
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, BlacksmithCost.Free ? BlacksmithCost.NoCharge : retail);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith modify save failed ({exception.GetType().Name}); nothing changed.");
            result = Refuse("save failed");
            return true;
        }
        var price = task == BlacksmithModifyWireCodec.SimpleTask ? $"{retail.Gold} gold" : $"{retail.LegacyPoints} Legacy Points";
        var gems = BlacksmithModifyWireCodec.GemsOfEach(action.Kind);
        switch (outcome.Outcome)
        {
            case WeaponServiceOutcome.Applied:
                result = GameProtocolResult.One(BlacksmithModifyWireCodec.BuildResult(task, action.Sequence,
                    new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Shown.Definition)));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith modify: weapon #{saved.Id} catalog {saved.CatalogId} " +
                    (action.Kind == BlacksmithModifyWireCodec.KindEmblem
                        ? $"emblems {saved.Emblem1Override}/{saved.Emblem6Override} -> {updated.Emblem1Override}/{updated.Emblem6Override} " +
                          $"(flags {saved.EmblemModificationFlags} -> {updated.EmblemModificationFlags})"
                        : $"Max Temper capacity {saved.MaximumTemperCapacity} -> {updated.MaximumTemperCapacity}") +
                    $", modifications {saved.UsedModificationPoints} -> {used}, usage saved {saved.Usage} -> {updated.Usage}, " +
                    (BlacksmithCost.Free
                        ? $"blacksmithCost free: 0 taken (the retail price is {price} and {gems} of each gem)."
                        : $"-{price} and -{gems} of each gem (now gold {outcome.Economy!.Gold}, Legacy Points {outcome.Economy.LegacyPoints})."));
                if (outcome.ArsenalCopyKept)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                        "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
                return true;
            case WeaponServiceOutcome.InsufficientGold:
                result = Fail(BlacksmithModifyWireCodec.InsufficientGold, $"price {price}, gold {outcome.Economy?.Gold}");
                return true;
            case WeaponServiceOutcome.InsufficientLegacyPoints:
                result = Fail(BlacksmithModifyWireCodec.InsufficientLegacyPoints, $"price {price}, Legacy Points {outcome.Economy?.LegacyPoints}");
                return true;
            case WeaponServiceOutcome.NotEnoughItems:
                result = Fail(BlacksmithModifyWireCodec.NotEnoughGems, $"{gems} of each gem needed");
                return true;
            default:
                result = Refuse(outcome.Outcome.ToString());
                return true;
        }
    }

    /// <summary>The start line of the flag modify of testing.blacksmith.</summary>
    public static string StartLine(BlacksmithTestingRule rule, BlacksmithCostTestingRule cost) =>
        "Blacksmith modify: " + (rule.HasFlag(BlacksmithTestingRule.Modify)
            ? "on (Simple Modification 229 and Detailed Modification 228 list every saved copy; Emblem, 2 modification points, sets " +
              "Emblem 1 (Thrust, Crescent, Moon, Pierce) or Emblem 6 (also Fan, Eclipse), and Max Temper, 1 point, raises the temper " +
              "capacity by 1; the points must fit usage / 51; " +
              (cost == BlacksmithCostTestingRule.Free
                  ? "nothing is taken under blacksmithCost free, while Simple Modification shows 1 Gold"
                  : "229 takes the client's gold and 228 its Legacy Points, with 2 (Emblem) or 1 (Max Temper) of each gem") +
              "; Basic and Increase Value are refused)."
            : "off (every Modify row is refused unchanged).");
}
