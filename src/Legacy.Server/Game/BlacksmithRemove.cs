using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class BlacksmithRemove
{
    private sealed record IssuedRow(WeaponInstance Saved, ArmoryRosterEntry Shown, long Cost);

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, DateTimeOffset CharacterCreatedAt,
        int Scene, int Target, byte Mode, int Sequence, IReadOnlyDictionary<byte, IssuedRow> Rows);

    private sealed class RemoveSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, RemoveSession> Sessions = new();

    /// <summary>Legacy Points of a Remove Tempering.</summary>
    public static long RetailCost(byte rank, int points)
    {
        if (rank > 5)
            throw new ArgumentOutOfRangeException(nameof(rank));
        ArgumentOutOfRangeException.ThrowIfNegative(points);
        return (7L * (rank + 1) * points + 1) / 2;
    }

    /// <summary>The row's cost under the cost rule in force.</summary>
    public static long CostOf(byte rank, int points) => BlacksmithCost.Free ? 0 : RetailCost(rank, points);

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
        if (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != BlacksmithRemoveWireCodec.RemoveTask ||
            repository is not (IWeaponServiceRepository and ICharacterEconomyRepository))
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryList(session, packet, world, repository, weapons, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryRemove(session, packet, world, repository, out result);
        return false;
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, BlacksmithRemoveWireCodec.RemoveTask, CityMarketServices.BlacksmithRole))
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
                rows[token] = new IssuedRow(copy, entry, CostOf(definition.Rank, copy.UsedTemperPoints));
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        var ordered = rows.OrderBy(item => item.Key).Select(item => item.Value).ToArray();
        var state = Sessions.GetOrCreateValue(session);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, character.CreatedAt, session.CurrentSceneKey,
            target, mode, sequence, rows);
        result = GameProtocolResult.One(BlacksmithRemoveWireCodec.BuildList(sequence, economy.LegacyPoints,
            ordered.Select(row => new BlacksmithRemoveWireCodec.RemoveRow(row.Shown, row.Cost)).ToArray()));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {BlacksmithRemoveWireCodec.RemoveTask} list: " +
            $"{ordered.Length} weapons, Legacy Points {economy.LegacyPoints}, costs {string.Join("/", ordered.Select(row => row.Cost))}" +
            (BlacksmithCost.Free ? " (blacksmithCost free)" : "") +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryRemove(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list || !ReferenceEquals(list.World, world) ||
            list.Account != session.AccountId || list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey ||
            session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, BlacksmithRemoveWireCodec.RemoveTask, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Remove needs a new list.
        state.List = null;
        GameProtocolResult Refuse(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith remove request {sequence}: refused 0x{code:X8} ({reason}).");
            return GameProtocolResult.One(BlacksmithRemoveWireCodec.BuildRefusal(sequence, code));
        }
        GameProtocolResult Fail(int code, string reason)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith remove request {sequence}: failed {code} ({reason}).");
            return GameProtocolResult.One(BlacksmithRemoveWireCodec.BuildFailure(sequence, code));
        }
        if (!BlacksmithRemoveWireCodec.TryParseAction(packet, out var action) || action.Target != list.Target ||
            action.Mode != list.Mode || action.Sequence <= list.Sequence)
        {
            result = Refuse(BlacksmithRemoveWireCodec.UnableToProcess, "malformed, foreign or replayed request");
            return true;
        }
        if (!list.Rows.TryGetValue(action.Token, out var row))
        {
            result = Refuse(BlacksmithRemoveWireCodec.UnableToProcess, $"token {action.Token} not issued");
            return true;
        }
        var saved = row.Saved;
        // The client's filter order: no tempering first, then the lock.
        if (saved.UsedTemperPoints == 0)
        {
            result = Fail(BlacksmithRemoveWireCodec.NoTempering, $"copy #{saved.Id} has no tempering");
            return true;
        }
        if (saved.IsLocked)
        {
            result = Refuse(BlacksmithRemoveWireCodec.UnableToProcess, $"copy #{saved.Id} is locked");
            return true;
        }
        var updated = saved with
        {
            AttackTemperLevel = 0,
            DamageTemperLevel = 0,
            DefenseTemperLevel = 0,
            LifeTemperLevel = 0,
            MusouTemperLevel = 0,
        };
        updated.Validate();
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                list.CharacterCreatedAt, saved, updated, new WeaponServiceCharge(0, row.Cost, []));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith remove save failed ({exception.GetType().Name}); nothing changed.");
            result = Refuse(BlacksmithRemoveWireCodec.UnableToProcess, "save failed");
            return true;
        }
        switch (outcome.Outcome)
        {
            case WeaponServiceOutcome.Applied:
                result = GameProtocolResult.One(BlacksmithRemoveWireCodec.BuildResult(action.Sequence, row.Cost,
                    new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), row.Shown.Definition)));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith remove: weapon #{saved.Id} catalog {saved.CatalogId} levels " +
                    $"{saved.AttackTemperLevel}/{saved.DamageTemperLevel}/{saved.DefenseTemperLevel}/{saved.LifeTemperLevel}/" +
                    $"{saved.MusouTemperLevel} -> 0 ({saved.UsedTemperPoints} points), -{row.Cost} Legacy Points (now " +
                    $"{outcome.Economy!.LegacyPoints})" + (BlacksmithCost.Free ? ", blacksmithCost free." : "."));
                if (outcome.ArsenalCopyKept)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                        "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
                return true;
            case WeaponServiceOutcome.InsufficientLegacyPoints:
                result = Fail(BlacksmithRemoveWireCodec.InsufficientLegacyPoints,
                    $"cost {row.Cost}, Legacy Points {outcome.Economy?.LegacyPoints}");
                return true;
            default:
                result = Refuse(BlacksmithRemoveWireCodec.UnableToProcess, outcome.Outcome.ToString());
                return true;
        }
    }

    /// <summary>The start line of the flag remove of testing.blacksmith.</summary>
    public static string StartLine(BlacksmithTestingRule rule, BlacksmithCostTestingRule cost) =>
        "Blacksmith remove: " + (rule.HasFlag(BlacksmithTestingRule.Remove)
            ? "on (Remove Tempering 235 lists every saved copy with its cost in Legacy Points, " +
              (cost == BlacksmithCostTestingRule.Free ? "0 under blacksmithCost free" : "3.5 x weapon level x temper points, rounded up") +
              ", and sets all five temper levels of the chosen copy to 0; specials, modifications, durability and capacity stay; " +
              "an untempered copy is answered 'There is no tempering to remove from this weapon.')."
            : "off (every Remove Tempering row is refused unchanged).");
}
