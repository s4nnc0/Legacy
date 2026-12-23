using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class BlacksmithGrinding
{
    private static GrindingTestingRule _rule = GrindingTestingRule.Off;

    public static GrindingTestingRule Rule => _rule;

    /// <summary>True when the Blacksmith's menu carries Expert Grinding 383 and its panel is answered.</summary>
    public static bool AtBlacksmith => _rule == GrindingTestingRule.Blacksmith;

    /// <summary>The l of each list (never 0 from the default source).</summary>
    internal static Func<uint> Nonces { get; set; } = () => (uint)Random.Shared.Next(1, int.MaxValue);

    /// <summary>The rule of every menu, list and action afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void Use(GrindingTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.grinding must be off or blacksmith.");
        _rule = rule;
    }

    private sealed record IssuedRow(WeaponInstance Saved, ClientWeaponDefinition Shown, bool Equipped);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Sequence, uint Nonce, IReadOnlyDictionary<byte, IssuedRow> Rows);

    private sealed class GrindSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, GrindSession> Sessions = new();

    public static bool StatusAllows(ushort catalogId, byte status) =>
        BlacksmithRules.StatusAllowsTemper(checked((ushort)(catalogId + 1)), status);

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!AtBlacksmith || packet.Length < 9 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Sessions.Remove(session);
            return false;
        }
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task != BlacksmithGrindingWireCodec.ExpertGrindingTask ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryList(session, packet, world, repository, weapons, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryGrind(session, packet, world, repository, weapons, out result);
        return false;
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, BlacksmithGrindingWireCodec.ExpertGrindingTask,
                CityMarketServices.BlacksmithRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;

        var rows = new Dictionary<byte, IssuedRow>();
        var shown = new List<(byte Token, ArmoryRosterEntry Entry)>();
        var skipped = new List<string>();
        var others = 0;
        foreach (var copy in character.Weapons
                     .OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            if (shown.Count >= ClientWeaponCatalog.ArmoryWireCapacity - 1)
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
                var released = definition.IsReleased ? definition : definition with { Availability = 1 };
                var entry = new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(copy)), released);
                var equipped = copy.Id == character.EquippedWeaponInstanceId;
                var token = equipped ? BlacksmithGrindingWireCodec.EquippedToken : BlacksmithWireCodec.TokenFor(others);
                ArmoryWireCodec.BuildRecord(1, entry);
                rows[token] = new IssuedRow(copy, released, equipped);
                shown.Add((token, entry));
                if (!equipped)
                    others++;
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        var held = (byte)Math.Min(economy.QuantityOf(BlacksmithGrindingWireCodec.OreItem), byte.MaxValue);
        var ore = BlacksmithCost.Free ? Math.Max(held, BlacksmithGrindingWireCodec.FreeOreHeld) : held;
        if (OreSupply.Infinite) ore = OreSupply.Held;
        var nonce = Nonces();
        var state = Sessions.GetOrCreateValue(session);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, sequence, nonce, rows);
        result = GameProtocolResult.One(BlacksmithGrindingWireCodec.BuildList(sequence, shown, ore, economy.Gold, nonce));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {BlacksmithGrindingWireCodec.ExpertGrindingTask} " +
            $"list: {shown.Count} weapons ({string.Join("/", shown.Select(row => $"{row.Entry.Instance.CatalogId}:{row.Token}"))}), gold " +
            $"{economy.Gold}, Ore {held}" + (BlacksmithCost.Free ? $" (shown {ore}, blacksmithCost free)" : "") +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryGrind(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        const ushort task = BlacksmithGrindingWireCodec.ExpertGrindingTask;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list ||
            !ReferenceEquals(list.World, world) || list.Account != session.AccountId || list.Character != session.CharacterId ||
            list.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, task, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Grinding needs a new list.
        state.List = null;
        GameProtocolResult Refuse(string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith grinding request {sequence}: refused " +
                $"0x{BlacksmithGrindingWireCodec.UnableToProcess:X8} ({reason}).");
            return GameProtocolResult.One(BlacksmithGrindingWireCodec.BuildRefusal(sequence));
        }
        if (!BlacksmithGrindingWireCodec.TryParseAction(packet, out var action) || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence)
        {
            result = Refuse("malformed, foreign or replayed request");
            return true;
        }
        if (action.I != 0 || action.J != unchecked((uint)list.Sequence) || action.K != 0 || action.L != list.Nonce)
        {
            result = Refuse($"i/j/k/l {action.I}/{action.J}/{action.K}/{action.L} are not the list's");
            return true;
        }
        if (action.Orb != 0)
        {
            result = Refuse($"orb {action.Orb}");
            return true;
        }
        if (!list.Rows.TryGetValue(action.Token, out var row))
        {
            result = Refuse($"token {action.Token} not issued");
            return true;
        }
        var saved = row.Saved;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            result = Refuse("no character");
            return true;
        }
        // The client's filter order.
        if (row.Equipped || character.EquippedWeaponInstanceId == saved.Id)
        {
            result = Refuse($"copy #{saved.Id} is equipped (with the testing arsenal it is the arsenal copy)");
            return true;
        }
        var rank = row.Shown.Rank;
        if (rank >= WeaponGrade.LineLength - 1)
        {
            result = Refuse($"copy #{saved.Id} catalog {saved.CatalogId} is R6");
            return true;
        }
        if (!StatusAllows(saved.CatalogId, WeaponArsenal.Status))
        {
            result = Refuse($"Status {WeaponArsenal.Status} does not allow level {rank + 2}");
            return true;
        }
        if (saved.IsLocked)
        {
            result = Refuse($"copy #{saved.Id} is locked");
            return true;
        }
        if (WeaponUsageRule.EffectiveUsage(saved) < WeaponUsageRule.Full)
        {
            result = Refuse($"copy #{saved.Id} usage {WeaponUsageRule.EffectiveUsage(saved)} is below {WeaponUsageRule.Full}");
            return true;
        }
        var nextId = checked((ushort)(saved.CatalogId + 1));
        if (!weapons.TryGet(nextId, out var next) || next.Rank != rank + 1)
        {
            result = Refuse($"catalog {nextId} is not rank {rank + 2} of the line");
            return true;
        }
        if (!next.IsReleased && !TestingArsenal.Current.Applies(character))
        {
            result = Refuse($"catalog {nextId} is unreleased and the testing arsenal does not apply to the character");
            return true;
        }
        WeaponInstance updated;
        try
        {
            updated = WeaponGrade.Graded(saved, next.Rank).Validate();
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException)
        {
            result = Refuse($"copy #{saved.Id}: {exception.Message}");
            return true;
        }
        var ore = BlacksmithGrindingWireCodec.OreNeeded(rank);
        var retail = new WeaponServiceCharge(0, 0, [new ItemStack(BlacksmithGrindingWireCodec.OreItem, ore)]);
        if (OreSupply.Infinite) retail = OreSupply.Without(retail);
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, BlacksmithCost.Free ? BlacksmithCost.NoCharge : retail);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith grinding save failed ({exception.GetType().Name}); nothing changed.");
            result = Refuse("save failed");
            return true;
        }
        if (outcome.Outcome != WeaponServiceOutcome.Applied)
        {
            result = Refuse(outcome.Outcome == WeaponServiceOutcome.NotEnoughItems ? $"{ore} Ore needed" : outcome.Outcome.ToString());
            return true;
        }
        var shown = next.IsReleased ? next : next with { Availability = 1 };
        var used = BlacksmithCost.Free ? 0 : ore;
        result = GameProtocolResult.One(BlacksmithGrindingWireCodec.BuildResult(action.Sequence,
            new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), shown), (byte)used));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith grinding: weapon #{saved.Id} catalog {saved.CatalogId} -> " +
            $"{updated.CatalogId} (level {rank + 1} -> {rank + 2}), capacity {saved.MaximumTemperCapacity} -> " +
            $"{updated.MaximumTemperCapacity}, usage saved {saved.Usage} -> {updated.Usage}, " +
            (BlacksmithCost.Free
                ? $"blacksmithCost free: 0 taken (the retail price is {ore} Ore)."
                : $"-{ore} Ore (now {outcome.Economy!.QuantityOf(BlacksmithGrindingWireCodec.OreItem)})."));
        if (outcome.ArsenalCopyKept)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
        return true;
    }

    /// <summary>The start line of testing.grinding.</summary>
    public static string StartLine(GrindingTestingRule rule, BlacksmithCostTestingRule cost) =>
        "Blacksmith grinding: " + (rule == GrindingTestingRule.Blacksmith
            ? "blacksmith (Expert Grinding 383 follows Temper in the Blacksmith's menu and lists every saved copy, the equipped one " +
              "greyed; a copy below R6, unlocked and at usage 255 rises to the next rank of its line, always, while the panel shows " +
              "90 %; capacity +4 up to R4, then at least 24; " +
              (cost == BlacksmithCostTestingRule.Free
                  ? "nothing is taken under blacksmithCost free, while the panel names 2..24 Ore"
                  : "it takes 2/4/6/12/24 Ore by rank and no gold") +
              "; an unreleased next rank needs the testing arsenal; open Temper first in a visit, else every row is grey)."
            : "off (no Expert Grinding row; a change of a copy's catalog id is refused unchanged).");
}
