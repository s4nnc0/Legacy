using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static partial class SpoilsReport
{
    private static readonly ConditionalWeakTable<GameSessionContext, ReportState> States = new();
    // 574's start after its report (5740205, FlasksReport) is registered with the type, before any 035F of the process.
    private static readonly ConcurrentDictionary<ushort, int> Registered = new([new(QuestBattleTable.Flasks.Task, FlasksReport.HouseSelector),
        new(QuestBattleTable.Bases.Task, BasesReport.HouseSelector), new(QuestBattleTable.Items.Task, ItemsReport.HouseSelector)]);

    /// <summary>The start registered for <paramref name="questId"/>'s report, or null.</summary>
    public static int? AfterConfirm(ushort questId) => Registered.TryGetValue(questId, out var selector) ? selector : null;

    /// <summary>C2S 035A (6 bytes) in the own House while a quest record waits: S2C 035A with its blob; false when none waits.</summary>
    public static bool TryOpen(GameSessionContext session, byte[] packet, WorldSnapshot world, IGameRepository repository,
        ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Configuration.ProgressionRules.Retail || packet.Length != SettlementCodec.RequestLength || session.PendingSceneKey != 0 ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return false;
        var progress = ProgressOf(repository, session);
        if (PendingRecord(progress) is not { } record || repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character)
            return false;
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        byte[] blob;
        try
        {
            blob = Blob(Quest(character, progress!, record, economy, weapons, RetailWardrobe.Gear));
        }
        catch (ArgumentException exception)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House report of quest {record.QuestId}: the blob was not built ({exception.Message}); " +
                "035A {seq, -1}.");
            return false;
        }
        var state = States.GetValue(session, _ => new ReportState());
        lock (state.Gate)
            state.Open = new OpenReport(sequence, record.Key, record.QuestId, blob.AsSpan(SettlementCodec.TokenAt, TokenLength).ToArray(), false);
        ConsoleLog.Info($"Game[{session.ConnectionId}] House report of quest {record.QuestId} (retail): 035A (seq {sequence}) with the blob of " +
            $"{blob.Length} bytes: grade {record.Evaluation}, {record.Knockouts} K.O.s, Honor {record.Honor} (Current {BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(SettlementCodec.CurrentHonorAt))}), " +
            $"{DrawnItems(record).Count} item piece(s), {DrawnCoins(record).Count} Old Coin(s), {RetailWardrobe.DrawnGear(record, character, progress!.Status, RetailWardrobe.Gear).Count} gear piece(s).");
        result = GameProtocolResult.One(FirstBattleReport.BuildReport(sequence, blob));
        return true;
    }

    /// <summary>C2S 035B (param 0xA0) of the open quest report, once: S2C 035B with the snapshot; −1 when it cannot be built.</summary>
    public static bool TryInventory(GameSessionContext session, byte[] packet, IGameRepository repository, ClientWeaponCatalog weapons,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!States.TryGetValue(session, out var state))
            return false;
        OpenReport open;
        lock (state.Gate)
        {
            if (state.Open is not { InventorySent: false } shown)
                return false;
            open = shown;
            state.Open = shown with { InventorySent = true };
        }
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var progress = ProgressOf(repository, session);
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        var shownValues = ProgressSnapshot.Read(repository, session.AccountId, session.CharacterId);
        var officer = OfficerBonus.OfficerFor(shownValues, repository, session.AccountId, session.CharacterId);
        var records = character is null ? [] : FirstBattleReport.ArmoryRecords(character, weapons);
        try
        {
            result = GameProtocolResult.One(SpoilsInventory.Of(sequence, OfficerBonus.BattleHeader(officer), records, economy, progress?.OldCoins,
                character is null ? null : (character, RetailWardrobe.GroupsOf(character, progress, RetailWardrobe.Gear))));
        }
        catch (ArgumentException exception)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House report of quest {open.QuestId}: 035B not built ({exception.Message}); {{seq, -1}}.");
            result = GameProtocolResult.One(InventoryRefused(sequence));
            return true;
        }
        var (gems, items) = SpoilsInventory.Held(economy);
        ConsoleLog.Info($"Game[{session.ConnectionId}] House report of quest {open.QuestId} (retail): 035B (seq {sequence}) with {records.Count} " +
            $"Armory record(s), {gems.Count} gem(s), {items.Count} item kind(s), {(progress?.OldCoins ?? []).Count} kind(s) of Old Coins.");
        return true;
    }

    /// <summary>S2C 035B {seq, −1} (10 bytes): the listener ends the task, no body read.</summary>
    public static byte[] InventoryRefused(int sequence)
    {
        var packet = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(packet, SettlementCodec.Inventory);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), -1);
        return packet;
    }

    /// <summary>The bytes of the token the client hands back: blob wire 24..38 → C2S 035F body[842..856].</summary>
    public const int TokenLength = 15;

    /// <summary>The First Battle's token: its blob's wire 24..38 are 0.</summary>
    public static ReadOnlySpan<byte> FirstBattleToken => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static bool IsConfirmBody(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> token) =>
        packet.Length == FirstBattleReport.ConfirmHeaderLength + SettlementCodec.DecisionsBodyLength &&
        BinaryPrimitives.ReadUInt16BigEndian(packet[12..]) == SettlementCodec.DecisionsBodyLength &&
        packet.Slice(FirstBattleReport.ConfirmHeaderLength + SettlementCodec.TokenEchoAt, TokenLength).SequenceEqual(token);

    /// <summary>C2S 035F of the open quest report: true with its answer; false when no quest report is open.</summary>
    public static bool TryConfirm(GameSessionContext session, byte[] packet, IGameRepository repository, ClientWeaponCatalog weapons,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!States.TryGetValue(session, out var state))
            return false;
        OpenReport? open;
        lock (state.Gate)
        {
            open = state.Open;
            state.Open = null;
        }
        if (open is null)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2));
        var frame = new List<byte[]> { FirstBattleReport.BuildConfirmed(sequence) };
        if (!open.InventorySent || !IsConfirmBody(packet, open.Token))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House report of quest {open.QuestId}: 035F (seq {sequence}, {packet.Length} bytes) " +
                $"{(open.InventorySent ? "with another length or token" : "before its 035B")}; answered {{seq, 0}}, nothing given, the record waits.");
            result = GameProtocolResult.One(frame[0]);
            return true;
        }
        var body = packet.AsSpan(FirstBattleReport.ConfirmHeaderLength, SettlementCodec.DecisionsBodyLength).ToArray();
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var store = SpoilsStore.Of(repository);
        var gear = RetailWardrobe.Gear;
        string outcome;
        var settled = false;
        CharacterProgress? after = null;
        try
        {
            var given = character is null || store is null ? null : store.TrySettle(CharacterProgressIdentity.Of(character), open.Key,
                (record, progress, economy, stored) => SpoilsRules.Decide(record, body, economy, stored, progress, weapons, gear));
            outcome = given is null ? "no character or no records" : $"{given.Outcome}: {given.Grant?.Text ?? "nothing"}";
            settled = given?.Outcome == SpoilsOutcome.Settled;
            after = given?.Progress;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outcome = $"the storage failed ({exception.GetType().Name}); the record waits";
        }
        var durability = settled && character is not null ? Wear(session, repository, character) : "unchanged";
        var start = settled && AfterConfirm(open.QuestId) is { } selector && session.OutstandingClientScript is null ? selector : (int?)null;
        ConsoleLog.Info($"Game[{session.ConnectionId}] House report of quest {open.QuestId} (retail): 035F (seq {sequence}): '{open.Key}' {outcome}, " +
            $"Durability {durability}; answered {{seq, 0}}{(start is { } script ? $", then 7602 of {script}" : "")}.");
        if (start is { } next)
        {
            session.OutstandingClientScript = next;
            session.StartedClientScripts.Add(next);
        }
        if (FirstBattleReport.OwnIdentity(session, repository, (byte)(AnyPending(after ?? ProgressOf(repository, session)) ? 1 : 0)) is { } identity)
            frame.Add(identity);
        if (start is { } last)
            frame.Add(ClientScriptArguments.BuildStartWithEntity(last, 1, GameWireCodec.PlayerEntityId));
        result = GameProtocolResult.Aggregate([.. frame]);
        return true;
    }

    /// <summary>
    /// Main Commands ▸ Old Coins: the held coins of the character's record in their order, each {id, count}; none without a record.
    /// </summary>
    public static IReadOnlyList<ItemStack> CoinShelf(IGameRepository repository, int accountId, int characterId)
    {
        CharacterProgress? progress;
        try
        {
            progress = CharacterProgressStore.Of(repository)?.GetProgress(accountId, characterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            progress = null;
        }
        return (progress?.OldCoins ?? []).Where(coin => coin is { Count: > 0 }).Take(CharacterProgress.OldCoinKinds)
            .Select(coin => new ItemStack(coin.CoinId, Math.Min(coin.Count, CharacterProgress.OldCoinLimit))).ToArray();
    }

    /// <summary>C2S 035D (another panel) closes an open quest report.</summary>
    public static void PanelOpened(GameSessionContext session)
    {
        if (States.TryGetValue(session, out var state))
            lock (state.Gate)
                state.Open = null;
    }

    /// <summary>
    /// The equipped weapon's Temper Durability less 1 once, as the Durability window showed it (0 is read as full, the least kept is 1), as
    /// the First Battle's report does.
    /// </summary>
    private static string Wear(GameSessionContext session, IGameRepository repository, Character character)
    {
        var equipped = character.Weapons.FirstOrDefault(item => item.Id == character.EquippedWeaponInstanceId);
        if (equipped is null || repository is not IWeaponServiceRepository service)
            return "unchanged (no equipped weapon)";
        var before = equipped.TemperDurability == 0 ? WeaponInstance.MaximumDurability : equipped.TemperDurability;
        var after = (byte)Math.Max(1, before + FirstBattleReport.DurabilityChange);
        try
        {
            var outcome = service.ApplyWeaponService(character.AccountId, character.Id, character.CreatedAt, equipped,
                equipped with { TemperDurability = after }, new WeaponServiceCharge(0, 0, []));
            return $"{before} -> {after} ({outcome.Outcome})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] House report: the Durability of weapon {equipped.Id} not saved ({exception.GetType().Name}).");
            return "unchanged (the storage failed)";
        }
    }

    private static CharacterProgress? ProgressOf(IGameRepository repository, GameSessionContext session)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>An opened quest report: the 035A's sequence, the record's key and quest, the blob's token, whether its 035B went.</summary>
    private sealed record OpenReport(int Sequence, string Key, ushort QuestId, byte[] Token, bool InventorySent);

    private sealed class ReportState
    {
        public readonly Lock Gate = new();
        public OpenReport? Open;
    }
}
