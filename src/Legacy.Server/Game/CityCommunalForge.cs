using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Communal Forge's Add Element of the Markets, open while its menu is (<see cref="CityCommunal"/>).</summary>
public static class CityCommunalForge
{
    /// <summary>The forge tier of the list: the Large Forge's and the Masters Forge's 6, every weapon level.</summary>
    public const byte Tier = 6;

    /// <summary>The offset of the list, which the client adds to the rate it shows: none here.</summary>
    public const uint Offset = 0;

    /// <summary>The rolls: success (below the shown rate), special elemental upgrade and orb kept, each of 100.</summary>
    internal static Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    /// <summary>The gold of an attempt on a weapon of <paramref name="rank"/> (0..5): 200·max(1, rank + 1).</summary>
    public static long GoldFor(byte rank) => 200L * Math.Max(1, rank + 1);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, int Sequence, uint Nonce, IReadOnlyDictionary<byte, ArmoryRosterEntry> Rows,
        IReadOnlyDictionary<byte, WeaponInstance> Saved, IReadOnlyDictionary<ushort, int> Orbs);

    /// <summary>The one list a player has out; a new list or any action takes its place.</summary>
    private static readonly ConditionalWeakTable<GameSessionContext, IssuedList> Lists = new();

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!CityCommunal.On || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != CityCommunal.ForgeTask)
            return false;
        return (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) switch
        {
            GameOpcode.SceneTaskData => packet.Length == 13 && TryList(session, packet, world, repository, weapons, out result),
            GameOpcode.SceneTaskAction => TryAddElement(session, packet, world, repository, out result),
            _ => false,
        };
    }

    private static GameProtocolResult Refuse(GameSessionContext session, GameOpcode opcode, int sequence, int code, string reason)
    {
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Forge task {CityCommunal.ForgeTask} request {sequence}: refused 0x{code:X8} ({reason}).");
        return GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(opcode, sequence, code, CityCommunal.ForgeTask));
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        Lists.Remove(session);
        if (!CityCommunal.IsOpen(session, target, CityCommunal.ForgeTask) || mode != ArmoryWireCodec.InteractionMode)
        {
            result = Refuse(session, GameOpcode.SceneTaskData, sequence, BlacksmithWireCodec.UnableToProcess,
                $"target 0x{target:X8} mode {mode} is no open Communal Forge");
            return true;
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;

        var rows = new Dictionary<byte, ArmoryRosterEntry>();
        var saved = new Dictionary<byte, WeaponInstance>();
        var skipped = 0;
        foreach (var copy in character.Weapons
                     .OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            // The client's list loop reads at most 72 records with the marker.
            if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity - 1 || !weapons.TryGet(copy.CatalogId, out var definition))
            {
                skipped++;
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
                // One unreadable copy never fails the panel: it is left out.
                skipped++;
            }
        }
        var orbs = ForgeRules.Orbs.Select(orb => (Orb: orb, Held: economy.QuantityOf(orb))).Where(orb => orb.Held > 0).ToArray();
        var ore = OreSupply.Infinite ? OreSupply.Held : economy.QuantityOf(ForgeRules.Ore);
        var nonce = unchecked((uint)Random.Shared.Next(1, int.MaxValue));
        var ordered = rows.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
        Lists.AddOrUpdate(session, new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt,
            session.CurrentSceneKey, target, sequence, nonce, rows, saved, orbs.ToDictionary(orb => orb.Orb, orb => orb.Held)));
        result = GameProtocolResult.One(ForgeWireCodec.BuildList(sequence, CityCommunal.ForgeTask, ordered, orbs, ore, economy.Gold,
            new ForgeWireCodec.Profile(HouseForge.Technology, HouseForge.CraftingSkill, 0, HouseForge.TechnologyBonus, Tier, Offset), nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Forge 0x{target:X8} task {CityCommunal.ForgeTask} list: {ordered.Length} weapons" +
            (skipped == 0 ? "" : $" ({skipped} left out)") + $", gold {economy.Gold}, Ore {ore}, orbs " +
            string.Join("/", orbs.Select(orb => $"{orb.Orb}:{orb.Held}")) + ".");
        return true;
    }

    private static bool TryAddElement(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        // The list is single use: every action answers, and a new attempt needs a new list.
        Lists.TryGetValue(session, out var list);
        Lists.Remove(session);
        GameProtocolResult Refusal(string reason, int code = BlacksmithWireCodec.UnableToProcess) =>
            Refuse(session, GameOpcode.SceneTaskAction, sequence, code, reason);
        if (list is null || !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || !CityCommunal.IsOpen(session, list.Target, CityCommunal.ForgeTask))
        {
            result = Refusal("no list issued at an open Communal Forge");
            return true;
        }
        if (!ForgeWireCodec.TryParseAction(packet, out var action) || action.Target != list.Target ||
            action.Mode != ArmoryWireCodec.InteractionMode || action.Sequence <= list.Sequence || action.I != 0 ||
            action.J != unchecked((uint)list.Sequence) || action.K != 0 || action.L != list.Nonce)
        {
            result = Refusal("malformed, foreign or replayed request");
            return true;
        }
        if (!list.Saved.TryGetValue(action.Token, out var saved) || !list.Rows.TryGetValue(action.Token, out var row) ||
            !list.Orbs.ContainsKey(action.Orb))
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
        var gold = GoldFor(rank);
        var rate = ForgeRules.ShownPercent(ForgeRules.RatePercent(rank, level, HouseForge.Technology, HouseForge.CraftingSkill, Tier,
            communal: true), (int)Offset);
        var roll = Roll(HouseForge.RollRange);
        var success = roll < rate;
        var special = success && saved.ElementalSpecialUpgradeBars < WeaponInstance.MaximumElementalSpecialUpgradeBars &&
            (HouseForge.Rule == ForgeTestingRule.HouseBlueBar || Roll(HouseForge.RollRange) < HouseForge.SpecialChance);
        var kept = !success && Roll(HouseForge.RollRange) < HouseForge.OrbKeptChance;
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
                list.CharacterCreatedAt, saved, updated, new WeaponServiceCharge(gold, 0, items));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Communal Forge save failed ({exception.GetType().Name}); nothing changed.");
            result = Refusal("save failed");
            return true;
        }
        if (outcome.Outcome != WeaponServiceOutcome.Applied)
        {
            result = Refusal($"{outcome.Outcome}: {gold} gold, {ore} Ore and orb {action.Orb} for copy #{saved.Id}",
                outcome.Outcome == WeaponServiceOutcome.InsufficientGold ? BlacksmithWireCodec.InsufficientGold : BlacksmithWireCodec.UnableToProcess);
            return true;
        }
        var code = success ? (special ? 0u : 1u) : (kept ? 3u : 2u);
        result = GameProtocolResult.One(ForgeWireCodec.BuildResult(action.Sequence, CityCommunal.ForgeTask, code, ore, gold,
            HouseForge.CraftingSkill, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Definition)));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Communal Forge add element: weapon #{saved.Id} catalog {saved.CatalogId} L{rank + 1} " +
            $"{ForgeRules.ElementName(saved.ElementType)} {saved.ElementLevel} -> {ForgeRules.ElementName(updated.ElementType)} " +
            $"{updated.ElementLevel} with orb {action.Orb}, rate {rate}% (roll {roll}): {(success ? "success" : "failure")}, " +
            $"special {(special ? "yes" : "no")} (bars {updated.ElementalSpecialUpgradeBars}), orb {(kept ? "kept" : "used")}, " +
            $"-{gold} gold (now {outcome.Economy!.Gold}), -{ore} Ore (now {outcome.Economy.QuantityOf(ForgeRules.Ore)}).");
        if (outcome.ArsenalCopyKept)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
        return true;
    }
}
