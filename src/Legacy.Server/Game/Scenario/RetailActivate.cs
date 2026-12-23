using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class RetailActivate
{
    public const ushort ActivateTask = CityNpcMenus.ActivateWeapon;
    public const int EmptyListLength = 33;
    public const int RowLength = ArmoryWireCodec.RecordLength + 4;
    public const int UnableToProcess = CityMainCommands.UnableToProcess;

    /// <summary>The gold of a row: 0.</summary>
    public const long RowGold = 0;

    private sealed record IssuedList(WorldSnapshot World, int Account, int Character, int Scene, int Target, byte Mode, int Sequence,
        IReadOnlyDictionary<byte, WeaponInstance> Rows);

    private sealed class ActivateSession
    {
        public IssuedList? List { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, ActivateSession> Sessions = new();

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
        if (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != ActivateTask || repository is not ICharacterEconomyRepository)
            return false;
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryList(session, packet, world, repository, weapons, out result);
        if (opcode == GameOpcode.SceneTaskAction)
            return TryActivate(session, packet, world, out result);
        return false;
    }

    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!CityMarketServices.IsOpenRow(session, world, target, ActivateTask, CityMarketServices.BlacksmithRole))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = ((ICharacterEconomyRepository)repository).GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;

        var rows = new Dictionary<byte, WeaponInstance>();
        var shown = new List<ArmoryRosterEntry>();
        var skipped = new List<string>();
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
                var token = BlacksmithWireCodec.TokenFor(shown.Count);
                ArmoryWireCodec.BuildRecord(token, entry);
                rows[token] = copy;
                shown.Add(entry);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                skipped.Add($"#{copy.Id} ({exception.Message})");
            }
        }
        // The client keeps the list's Status: without progression it is the one every other list here carries.
        var status = ProgressionRules.Retail
            ? RetailBlacksmith.StatusOf(repository, session.AccountId, session.CharacterId)
            : WeaponArsenal.Status;
        var state = Sessions.GetOrCreateValue(session);
        state.List = new IssuedList(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, mode, sequence, rows);
        result = GameProtocolResult.One(BuildList(sequence, economy.Gold, status, shown));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith 0x{target:X8} task {ActivateTask} list: {shown.Count} weapons, gold " +
            $"{economy.Gold}, Status {status}, locked {shown.Count(entry => entry.Instance.IsLocked)}" +
            (skipped.Count == 0 ? "." : $"; left out {string.Join(", ", skipped)}."));
        return true;
    }

    private static bool TryActivate(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Sessions.TryGetValue(session, out var state) || state.List is not { } list || !ReferenceEquals(list.World, world) ||
            list.Account != session.AccountId || list.Character != session.CharacterId || list.Scene != session.CurrentSceneKey ||
            session.PendingSceneKey != 0 ||
            !CityMarketServices.IsOpenRow(session, world, list.Target, ActivateTask, CityMarketServices.BlacksmithRole))
            return false;
        var sequence = packet.Length >= 6 ? BinaryPrimitives.ReadInt32BigEndian(packet[2..]) : 0;
        // The list is single use: every action answers, and a new Activate needs a new list.
        state.List = null;
        var reason = !TryParseAction(packet, out var action) || action.Target != list.Target || action.Mode != list.Mode ||
                     action.Sequence <= list.Sequence
            ? "malformed, foreign or replayed request"
            : !list.Rows.TryGetValue(action.Token, out var copy)
                ? $"token {action.Token} not issued"
                : copy.IsLocked
                    ? $"copy #{copy.Id} is locked; the gold an activation takes is not known here"
                    : $"copy #{copy.Id} is not locked";
        ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith activate request {sequence}: refused 0x{UnableToProcess:X8} ({reason}).");
        result = GameProtocolResult.One(BlacksmithWireCodec.BuildRefusal(GameOpcode.SceneTaskAction, sequence, UnableToProcess, ActivateTask));
        return true;
    }

    /// <summary>The start line of the flag activate of testing.blacksmith; without the flag there is none.</summary>
    public const string StartLine = "Blacksmith activate: on (Activate 108 lists every saved copy; no copy is locked, so the client shows " +
        "each row grey with 'This weapon has not been locked.').";

    /// <summary>The list of task 108: 33 + 48·N bytes, every row's gold <see cref="RowGold"/>.</summary>
    public static byte[] BuildList(int sequence, long gold, byte status, IReadOnlyList<ArmoryRosterEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(rows), "An Activate list holds at most 71 rows.");
        if (status > CharacterProgress.MaximumStatus)
            throw new ArgumentOutOfRangeException(nameof(status));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(ActivateTask);
        writer.WriteUInt32(Wire(gold));
        writer.WriteByte(status);
        writer.WriteInt32(rows.Count);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteBytes(new byte[7]);
        for (var index = 0; index < rows.Count; index++)
        {
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(BlacksmithWireCodec.TokenFor(index), rows[index]));
            writer.WriteUInt32(Wire(RowGold));
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return writer.ToArray();
    }

    /// <summary>The client's Activate action: len 1, the row's token; 16 bytes.</summary>
    public sealed record ActivateAction(int Sequence, byte Mode, int Target, byte Token);

    public static bool TryParseAction(ReadOnlySpan<byte> packet, out ActivateAction action)
    {
        action = null!;
        if (packet.Length != 16 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.SceneTaskAction ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != ActivateTask ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) != 1)
            return false;
        action = new ActivateAction(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[8],
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]), packet[15]);
        return true;
    }

    /// <summary>A u32 of the panel: gold is never negative and stays below 2^31.</summary>
    private static uint Wire(long value) => (uint)Math.Clamp(value, 0, int.MaxValue);
}
