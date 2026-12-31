using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Blacksmith's services (<see cref="BlacksmithTestingRule"/>).</summary>
public static class CityBlacksmith
{
    private static BlacksmithTestingRule _rule = BlacksmithTestingRule.None;

    /// <summary>The special-upgrade roll: a value below 15 out of 226 grants one.</summary>
    internal static Func<int, int> SpecialRoll { get; set; } = bound => Random.Shared.Next(bound);

    public const int SpecialChance = 15;
    public const int SpecialRange = 226;

    public static BlacksmithTestingRule Rule => _rule;

    public static void Use(BlacksmithTestingRule rule)
    {
        if ((rule & ~BlacksmithTestingRule.All) != 0)
            throw new InvalidDataException($"testing.blacksmith has an unknown value ({(int)rule}).");
        if (rule.HasFlag(BlacksmithTestingRule.Specials) && !rule.HasFlag(BlacksmithTestingRule.Temper))
            throw new InvalidDataException("testing.blacksmith: specials needs temper.");
        _rule = rule;
    }

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, ushort Task, int Sequence, IReadOnlyDictionary<byte, ArmoryRosterEntry> Rows,
        IReadOnlyDictionary<byte, WeaponInstance> Saved);

    private sealed class BlacksmithSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, BlacksmithSession> Sessions = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        // testing.progression retail: the Blacksmith's services of a new character's way (Game.Scenario.RetailBlacksmith).
        if (ProgressionRules.Retail) { if (packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0) return false; } else
        if (_rule == BlacksmithTestingRule.None || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Sessions.Remove(session);
            return false;
        }
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (ProgressionRules.Retail) { if (task is not (BlacksmithWireCodec.TemperTask or BlacksmithWireCodec.MaxTemperTask) || repository is not (IWeaponServiceRepository and ICharacterEconomyRepository)) return false; } else
        if (task is not (BlacksmithWireCodec.TemperTask or BlacksmithWireCodec.MaxTemperTask) ||
            !_rule.HasFlag(BlacksmithTestingRule.Temper) ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryTemperList(session, packet, world, repository, weapons, task, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryTemper(session, packet, world, repository, weapons, task, out result);
        return false;
    }

    private static bool TryTemperList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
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
        var ordered = rows.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
        var state = Sessions.GetOrCreateValue(session);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, task, sequence, rows, saved);
        if (ProgressionRules.Retail) result = GameProtocolResult.One(BlacksmithWireCodec.BuildTemperList(sequence, task, economy.Gold,
            Scenario.RetailBlacksmith.StatusOf(repository, session.AccountId, session.CharacterId), ordered, economy)); else
        if (BlacksmithCost.Free) result = GameProtocolResult.One(BlacksmithCost.PatchTemperList(BlacksmithWireCodec.BuildTemperList(sequence,
            task, economy.Gold, WeaponArsenal.Status, ordered, economy))); else
        result = GameProtocolResult.One(BlacksmithWireCodec.BuildTemperList(sequence, task, economy.Gold, WeaponArsenal.Status,
            ordered, economy));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {task} list: {ordered.Length} weapons, gold " +
            $"{economy.Gold}, gems {string.Join("/", BlacksmithWireCodec.Gems.Select(gem => $"{gem}:{economy.QuantityOf(gem)}"))}" +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryTemper(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, ushort task, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list || list.Task != task ||
            !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, task, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Temper needs a new list.
        state.List = null;
        GameProtocolResult Refuse(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith temper request {sequence}: refused 0x{code:X8} ({reason}).");
            return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, code, task));
        }
        if (!BlacksmithWireCodec.TryParseTemperAction(packet, out var action) || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence)
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess, "malformed, foreign or replayed request");
            return true;
        }
        var maxTemper = task == BlacksmithWireCodec.MaxTemperTask;
        if (!list.Saved.TryGetValue(action.Token, out var saved) || !list.Rows.TryGetValue(action.Token, out var row))
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess, $"token {action.Token} or material {action.Material} not issued");
            return true;
        }
        if (maxTemper && !ForgeChiRules.CanMaxTemper(saved))
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess, "Max Temper needs a degraded Chi state");
            return true;
        }
        if (maxTemper ? !BlacksmithWireCodec.Jewels.Contains(action.Material) : action.Material != 0)
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess, $"invalid material {action.Material} for task {task}");
            return true;
        }
        if (action.Stat is < 1 or > 5)
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess, $"stat {action.Stat}");
            return true;
        }
        var level = BlacksmithRules.LevelOf(saved, action.Stat);
        if (ProgressionRules.Retail) { if (Scenario.RetailBlacksmith.TemperRefusal(saved, action.Stat, Scenario.RetailBlacksmith.StatusOf(repository, list.Account, list.Character)) is { } refusal) { result = Refuse(BlacksmithWireCodec.UnableToProcess, refusal); return true; } } else
        if (level >= WeaponInstance.MaximumTemperLevelPerStat || saved.IsLocked ||
            saved.UsedTemperPoints + level + 1 > saved.MaximumTemperCapacity ||
            !BlacksmithRules.StatusAllowsTemper(saved.CatalogId, WeaponArsenal.Status))
        {
            result = Refuse(BlacksmithWireCodec.UnableToProcess,
                $"copy #{saved.Id} stat {action.Stat} level {level}, {saved.UsedTemperPoints}/{saved.MaximumTemperCapacity} points, locked {saved.IsLocked}");
            return true;
        }
        var price = BlacksmithRules.TemperPrice(row.Definition.Rank, level, 0, 0);
        var gems = BlacksmithRules.GemsForNextLevel(level);
        var updated = BlacksmithRules.WithTemperLevel(saved, action.Stat, checked((byte)(level + 1))) with
        {
            // Regular temper does not restore the Chi weapon's durability.
            TemperDurability = saved.ChiLevel == 0 ? WeaponInstance.MaximumDurability : (byte)WeaponWear.DurabilityOf(saved),
        };
        if (maxTemper) updated = ForgeChiRules.Restore(updated);
        var speedSpecial = updated.ChiSpeedBonus > saved.ChiSpeedBonus;
        var special = false;
        // testing.progression retail: a Temper may grant a special upgrade (Game.Scenario.RetailBlacksmith.GrantsSpecial).
        if (ProgressionRules.Retail) { if (Scenario.RetailBlacksmith.GrantsSpecial(saved, action.Stat)) { updated = BlacksmithRules.WithSpecial(updated, action.Stat, checked((byte)(BlacksmithRules.SpecialOf(saved, action.Stat) + 1))); special = true; } } else
        if (_rule.HasFlag(BlacksmithTestingRule.Specials) &&
            BlacksmithRules.SpecialOf(saved, action.Stat) < WeaponInstance.MaximumSpecialUpgradePerStat &&
            SpecialRoll(SpecialRange) < SpecialChance)
        {
            updated = BlacksmithRules.WithSpecial(updated, action.Stat, checked((byte)(BlacksmithRules.SpecialOf(saved, action.Stat) + 1)));
            special = true;
        }
        updated.Validate();
        WeaponServiceResult outcome;
        try
        {
            // Preserve the Free rule for gold and normal gems.
            var items = new List<ItemStack>();
            if (!BlacksmithCost.Free) items.Add(new(action.Stat, gems));
            if (maxTemper) items.Add(new(action.Material, 1));
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, new WeaponServiceCharge(BlacksmithCost.Free ? 0 : price, 0, items));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith temper save failed ({exception.GetType().Name}); nothing changed.");
            result = Refuse(BlacksmithWireCodec.UnableToProcess, "save failed");
            return true;
        }
        switch (outcome.Outcome)
        {
            case WeaponServiceOutcome.Applied:
                result = GameProtocolResult.One(BlacksmithWireCodec.BuildTemperResult(action.Sequence, task, outcome.Economy!.Gold,
                    new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Definition),
                    action.Stat, special, speedSpecial));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith temper: weapon #{saved.Id} catalog {saved.CatalogId} stat " +
                    $"{action.Stat} {level}->{level + 1}, -{price} gold (now {outcome.Economy.Gold}), -{gems} gem {action.Stat}, " +
                    $"special {(special ? "yes" : "no")}.");
                if (BlacksmithCost.Free) ConsoleLog.Info(BlacksmithCost.FreeLine(session.ConnectionId, price, gems, action.Stat));
                if (maxTemper) ConsoleLog.Info($"Game[{session.ConnectionId}] Max Temper: weapon #{saved.Id}, Chi restored, " +
                    $"speed +{saved.ChiSpeedBonus}->+{updated.ChiSpeedBonus}, stone {action.Material} used.");
                if (outcome.ArsenalCopyKept)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                        "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
                return true;
            case WeaponServiceOutcome.InsufficientGold:
                result = Refuse(BlacksmithWireCodec.InsufficientGold, $"price {price}, gold {outcome.Economy?.Gold}");
                return true;
            default:
                result = Refuse(BlacksmithWireCodec.UnableToProcess, outcome.Outcome.ToString());
                return true;
        }
    }
}
