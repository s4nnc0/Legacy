using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>An item a settlement lists in "Items Acquired": its id and how many pieces.</summary>
public sealed record SettlementItem(ushort ItemId, int Count);

/// <summary>What a reward panel of script command 45 shows and gives.</summary>
public sealed record Settlement
{
    /// <summary>
    /// The reward's key among the character's applied keys (with <see cref="SettlementProtocol.ItemsKeySuffix"/> for the items).
    /// </summary>
    public required string RewardKey { get; init; }

    /// <summary>The quest of the Grade window, 0..1000.</summary>
    public ushort QuestId { get; init; }

    /// <summary>The Quest Evaluation, 0..7.</summary>
    public byte Evaluation { get; init; }

    /// <summary>The Honor given.</summary>
    public uint Honor { get; init; }

    /// <summary>The gold given.</summary>
    public uint Gold { get; init; }

    /// <summary>
    /// The items of "Items Acquired", each id once: items other than gems 1..5 and Ore 174, of the client's item table, together at most
    /// 264 pieces.
    /// </summary>
    public IReadOnlyList<SettlementItem> Items { get; init; } = [];

    /// <summary>The Status the reward sets with its Honor in the same grant (null: unchanged).</summary>
    public byte? Status { get; init; }

    /// <summary>
    /// The personal domestic gains of a quest's hand-in under retail, given once with the reward (<see cref="RewardGrant.DomesticGains"/>):
    /// five values, or none.
    /// </summary>
    public IReadOnlyList<byte> DomesticGains { get; init; } = [];

    /// <summary>Throws <see cref="ArgumentException"/> for a settlement the panel cannot show as it is.</summary>
    public void Check()
    {
        if (DomesticGains is null || DomesticGains.Count is not (0 or CharacterProgress.DomesticSkills) || DomesticGains.Count > 0 && Evaluation is < 2 or > 7)
            throw new ArgumentException($"A settlement's domestic gains are none or {CharacterProgress.DomesticSkills} values, with a grade 2..7.", nameof(DomesticGains));
        ArgumentException.ThrowIfNullOrWhiteSpace(RewardKey);
        if (RewardKey.EndsWith(SettlementProtocol.ItemsKeySuffix, StringComparison.Ordinal))
            throw new ArgumentException($"A settlement's reward key does not end with {SettlementProtocol.ItemsKeySuffix}, the items' suffix.", nameof(RewardKey));
        if (RewardKey.Length + SettlementProtocol.ItemsKeySuffix.Length > CharacterProgress.MaximumRewardKeyLength)
            throw new ArgumentException($"A settlement's reward key is at most " +
                $"{CharacterProgress.MaximumRewardKeyLength - SettlementProtocol.ItemsKeySuffix.Length} characters.", nameof(RewardKey));
        if (QuestId > CharacterProgress.MaximumQuestId)
            throw new ArgumentOutOfRangeException(nameof(QuestId), $"A quest is 0..{CharacterProgress.MaximumQuestId}.");
        if (Evaluation > SettlementCodec.MaximumEvaluation)
            throw new ArgumentOutOfRangeException(nameof(Evaluation), $"A Quest Evaluation is 0..{SettlementCodec.MaximumEvaluation}.");
        if (Gold > CharacterEconomy.MaximumGold)
            throw new ArgumentOutOfRangeException(nameof(Gold), $"The gold of a reward is at most {CharacterEconomy.MaximumGold}.");
        if (Status > CharacterProgress.MaximumStatus)
            throw new ArgumentOutOfRangeException(nameof(Status), $"The Status is 0..{CharacterProgress.MaximumStatus} (24:130 + Status).");
        ArgumentNullException.ThrowIfNull(Items);
        if (Items.Any(item => item is null || item.Count <= 0 || !SettlementProtocol.IsListable(item.ItemId)) ||
            Items.Select(item => item.ItemId).Distinct().Count() != Items.Count ||
            Items.Sum(item => (long)item.Count) > SettlementCodec.MaximumItemPieces)
            throw new ArgumentException("A settlement lists each item once, items of the item table other than gems 1..5 and Ore " +
                $"174, at most {SettlementCodec.MaximumItemPieces} pieces together.", nameof(Items));
    }
}

public static class SettlementProtocol
{
    /// <summary>The key of a settlement's items: the reward key with this suffix.</summary>
    public const string ItemsKeySuffix = "/items";

    private static readonly ConditionalWeakTable<GameSessionContext, SessionState> States = new();

    public static void Offer(GameSessionContext session, Settlement settlement)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(settlement);
        settlement.Check();
        var state = States.GetValue(session, _ => new SessionState());
        lock (state.Gate)
            state.Offered = settlement;
    }

    /// <summary>
    /// Withdraws the offer of <paramref name="rewardKey"/> the next C2S 035D would take (a panel already shown keeps its items for its C2S
    /// 0360): true when one was withdrawn.
    /// </summary>
    public static bool Withdraw(GameSessionContext session, string rewardKey)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rewardKey);
        if (!States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
        {
            if (state.Offered is null || !string.Equals(state.Offered.RewardKey, rewardKey, StringComparison.Ordinal))
                return false;
            state.Offered = null;
            return true;
        }
    }

    public static bool ShownWithoutItems(GameSessionContext session, string rewardKey)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rewardKey);
        if (!States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
            return state.LastShown is { } shown && shown.Empty && string.Equals(shown.Key, rewardKey, StringComparison.Ordinal);
    }

    public static bool ShownFor(GameSessionContext session, string rewardKey)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rewardKey);
        if (!States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
            return state.LastShown is { } shown && string.Equals(shown.Key, rewardKey, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="itemId"/> may be listed: an item of the client's item table, not a gem (1..5), not Ore (174).
    /// </summary>
    public static bool IsListable(ushort itemId) =>
        itemId > SettlementCodec.LastGem && itemId != ForgeRules.Ore && CityItemCategories.Of(itemId) is not null;

    /// <summary>
    /// The settlement's C2S packets (035D, 035B after the windows, 0360, 0362): true with the reply in <paramref name="result"/>.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository,
        out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        result = GameProtocolResult.None;
        if (packet.Length < 2)
            return false;
        // testing.progression retail: the panel's storage for the one 035B builder and the windows' decision (SettlementRetail).
        if (Configuration.ProgressionRules.Retail) SettlementRetail.Use(repository);
        switch (BinaryPrimitives.ReadUInt16BigEndian(packet))
        {
            case SettlementCodec.RewardPanel:
                result = RewardPanel(session, packet, repository);
                return true;
            case SettlementCodec.Inventory:
                return TryInventory(session, packet, out result);
            case SettlementCodec.Decisions:
                result = DecisionsMade(session, packet, repository);
                return true;
            case SettlementCodec.LieutenantReport:
                result = LieutenantReport(session, packet);
                return true;
            default:
                return false;
        }
    }

    private static GameProtocolResult RewardPanel(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        if (packet.Length != SettlementCodec.RequestLength)
            throw new InvalidDataException($"Reward panel request (035D) is {SettlementCodec.RequestLength} bytes, not {packet.Length}.");
        RequireAuthenticated(session);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var state = States.GetValue(session, _ => new SessionState());
        Settlement? offered;
        uint token;
        lock (state.Gate)
        {
            offered = state.Offered;
            state.Offered = null;
            state.Open = null;
            token = offered is null ? 0 : ++state.Tokens;
        }
        if (offered is null)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 035D (seq {sequence}): nothing to settle; closed with " +
                "{seq, -1} before its windows.");
            return GameProtocolResult.One(SettlementCodec.Close(sequence));
        }

        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var store = CharacterProgressStore.Of(repository);
        if (character is null || store is null)
            return Refused(session, sequence, offered, character is null ? "the character is unknown" : "the storage keeps no progress records");
        var identity = CharacterProgressIdentity.Of(character);
        RewardResult given;
        try
        {
            // The Status goes with the Honor in one grant (one save): a storage error gives neither; no item is in it (NoRoom would refuse
            // both).
            if (Configuration.ProgressionRules.Retail && offered.DomesticGains.Count > 0) given = store.TryApplyReward(identity, offered.RewardKey, new RewardGrant { HonorDelta = offered.Honor, GoldDelta = offered.Gold, Status = offered.Status, DomesticGains = offered.DomesticGains }); else
            given = store.TryApplyReward(identity, offered.RewardKey, new RewardGrant { HonorDelta = offered.Honor, GoldDelta = offered.Gold, Status = offered.Status });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Refused(session, sequence, offered, $"the storage failed ({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()})");
        }
        if (given.Outcome is not (RewardOutcome.Applied or RewardOutcome.AlreadyApplied) || given.Progress is not { } progress ||
            given.Economy is not { } economy)
            return Refused(session, sequence, offered, $"the reward was not given ({given.Outcome})");

        var (pieces, kinds, stack, held) = Listed(offered, progress, economy);
        var blob = new SettlementBlob
        {
            Token = token,
            ItemPieces = pieces,
            Honor = offered.Honor,
            Gold = offered.Gold,
            QuestId = offered.QuestId,
            Evaluation = offered.Evaluation,
            ItemKinds = kinds,
            StackLimit = stack,
            DomesticLevels = offered.Evaluation == 0 ? [] : [.. progress.Domestic.Select(skill => ProgressSnapshot.ShownDomesticLevel(skill.Level))],
            DomesticExperience = offered.Evaluation == 0 ? [] : [.. progress.Domestic.Select(skill => skill.Experience)],
        };
        // testing.progression retail: a quest's domestic gains.
        if (Configuration.ProgressionRules.Retail && offered.DomesticGains.Count > 0 && offered.Evaluation != 0)
        {
            var before = DomesticGains.Before(progress.Domestic, offered.DomesticGains);
            blob = blob with
            {
                DomesticLevels = [.. before.Select(skill => ProgressSnapshot.ShownDomesticLevel(skill.Level))],
                DomesticGains = offered.DomesticGains,
                DomesticExperience = [.. before.Select(skill => skill.Experience)],
            };
        }
        var reply = SettlementCodec.Reply(sequence, blob);
        lock (state.Gate)
        {
            state.Open = new Shown(offered, identity, token, pieces, stack, InventorySent: false);
            state.LastShown = (offered.RewardKey, pieces.Count == 0);
        }
        var shownText = $"Game[{session.ConnectionId}] Reward panel 035D (seq {sequence}): quest {offered.QuestId}, evaluation " +
            $"{offered.Evaluation} ({EvaluationName(offered.Evaluation)}), Honor {offered.Honor}, Gold {offered.Gold}, reward " +
            $"'{offered.RewardKey}' {given.Outcome}; {Describe(pieces)}{held}; Grade and Reward windows, blob " +
            $"{reply.Length - 12} bytes.";
        // Items of an undecided key left out (held already, too few free kinds) are a warning.
        if (offered.Items.Count > 0 && pieces.Count == 0 && !progress.AppliedRewardKeys.Contains(offered.RewardKey + ItemsKeySuffix, StringComparer.Ordinal)) ConsoleLog.Warning(shownText); else
        ConsoleLog.Info(shownText);
        // A Status given now reaches the client after the windows' blob.
        if (offered.Status is { } status && given.Outcome == RewardOutcome.Applied) return GameProtocolResult.Aggregate(reply, StatusPush.Promoted(session, status, 0)); else
        return GameProtocolResult.One(reply);
    }

    /// <summary>
    /// The pieces the panel lists, the free item kinds and the stack it sends, and a note when it lists none of the settlement's items.
    /// </summary>
    private static (IReadOnlyList<ushort> Pieces, byte Kinds, byte Stack, string Held) Listed(Settlement offered,
        CharacterProgress progress, CharacterEconomy economy)
    {
        // testing.progression retail (one 035B builder).
        if (SettlementRetail.OneBuilder) return SettlementRetail.Listed(offered, progress);
        if (offered.Items.Count == 0)
            return ([], 0, 0, "");
        if (progress.AppliedRewardKeys.Contains(offered.RewardKey + ItemsKeySuffix, StringComparer.Ordinal))
            return ([], 0, 0, " (its items were decided at an earlier panel; none listed)");
        var free = RetailHouse.ItemTypes - economy.OccupiedItemTypes;
        var heldAlready = offered.Items.Where(item => economy.QuantityOf(item.ItemId) > 0).Select(item => item.ItemId).ToArray();
        if (heldAlready.Length > 0 || free < offered.Items.Count)
            return ([], 0, 0, $" (none of its {offered.Items.Count} items listed: held already {(heldAlready.Length == 0 ? "none" :
                string.Join(", ", heldAlready))}, {Math.Max(free, 0)} free kinds of {RetailHouse.ItemTypes})");
        var pieces = offered.Items.SelectMany(item => Enumerable.Repeat(item.ItemId, item.Count)).ToArray();
        return (pieces, (byte)Math.Min(free, byte.MaxValue), ItemStacks.WireMaximum, "");
    }

    private static bool TryInventory(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != SettlementCodec.InventoryRequestLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != SettlementCodec.InventoryParam ||
            !States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
        {
            if (state.Open is not { InventorySent: false } open)
                return false;
            state.Open = open with { InventorySent = true };
        }
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        // testing.progression retail (one 035B builder): the snapshot of the House report's 035B (SettlementRetail).
        CharacterProgressIdentity? shown = null;
        if (SettlementRetail.OneBuilder) lock (state.Gate) shown = state.Open?.Identity;
        if (shown is { } identity)
        {
            result = GameProtocolResult.One(SettlementRetail.Inventory(session, sequence, identity));
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 035B (seq {sequence}): the inventory after the windows, " +
            $"result 0 with the empty body ({SettlementCodec.InventoryBodyLength} bytes).");
        result = GameProtocolResult.One(SettlementCodec.EmptyInventory(sequence));
        return true;
    }

    private static GameProtocolResult DecisionsMade(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        if (packet.Length < 8)
            throw new InvalidDataException($"Spoils decisions (0360) are {packet.Length} bytes, without their length.");
        RequireAuthenticated(session);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (length > SettlementCodec.DecisionsBodyMaximum || packet.Length != 8 + length)
            throw new InvalidDataException($"Spoils decisions (0360) name a body of {length} bytes in a packet of {packet.Length}.");
        var answer = GameProtocolResult.One(SettlementCodec.DecisionsAnswer(sequence));
        Shown? open = null;
        if (States.TryGetValue(session, out var state))
        {
            lock (state.Gate)
            {
                open = state.Open;
                state.Open = null;
            }
        }
        if (open is null || open.Pieces.Count == 0)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 0360 (seq {sequence}): {(open is null ? "no panel" : "no item")} " +
                "to decide; answered {seq, 0}.");
            return answer;
        }
        var body = packet[8..];
        if (length != SettlementCodec.DecisionsBodyLength || SettlementCodec.TokenOf(body) != open.Token)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Reward panel 0360 (seq {sequence}): a body of {length} bytes " +
                $"{(length == SettlementCodec.DecisionsBodyLength ? $"with token {SettlementCodec.TokenOf(body)}, not {open.Token}" : $"(not {SettlementCodec.DecisionsBodyLength})")}; " +
                "nothing given, answered {seq, 0}.");
            return answer;
        }
        // testing.progression retail (one 035B builder): the items as the windows decided them over the snapshot (SettlementRetail).
        if (SettlementRetail.OneBuilder)
        {
            SettlementRetail.Settle(session, sequence, open.Identity, open.Settlement.RewardKey + ItemsKeySuffix, open.Pieces, body);
            return answer;
        }

        var lines = new List<RewardItem>();
        var decided = new List<string>();
        foreach (var itemId in open.Pieces.Distinct())
        {
            var listed = 0;
            var marked = 0;
            for (var entry = 0; entry < open.Pieces.Count; entry++)
            {
                if (open.Pieces[entry] != itemId)
                    continue;
                listed++;
                if (SettlementCodec.Acquires(body, entry))
                    marked++;
            }
            var acquired = SettlementCodec.Acquired(marked, open.Stack, 0);
            decided.Add($"{itemId} x{listed}: {(marked == 0 ? "Discard" : $"Acquire, {acquired} acquired")}");
            if (acquired > 0)
                lines.Add(new RewardItem(itemId, acquired, ItemStacks.MaximumOf(itemId)));
        }
        var discarded = SettlementCodec.DiscardedKinds(body);
        string outcome;
        try
        {
            var store = CharacterProgressStore.Of(repository);
            outcome = store is null
                ? "no progress records, nothing given"
                : store.TryApplyReward(open.Identity, open.Settlement.RewardKey + ItemsKeySuffix,
                    new RewardGrant { Items = lines, ItemTypeCapacity = lines.Count == 0 ? 0 : RetailHouse.ItemTypes }).Outcome.ToString();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outcome = $"the storage failed ({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}), nothing given";
        }
        var text = $"Game[{session.ConnectionId}] Reward panel 0360 (seq {sequence}): {string.Join("; ", decided)}; items " +
            $"'{open.Settlement.RewardKey}{ItemsKeySuffix}' {outcome}{(discarded.Count == 0 ? "" : $"; kinds named discarded for room " +
            $"{string.Join(", ", discarded)} kept (the panel's inventory was empty)")}; answered {{seq, 0}}.";
        if (outcome is nameof(RewardOutcome.Applied) or nameof(RewardOutcome.AlreadyApplied) && (discarded.Count == 0))
            ConsoleLog.Info(text);
        else
            ConsoleLog.Warning(text);
        return answer;
    }

    private static GameProtocolResult LieutenantReport(GameSessionContext session, ReadOnlySpan<byte> packet)
    {
        if (packet.Length != SettlementCodec.LieutenantReportLength)
            throw new InvalidDataException($"C2S 0362 is {SettlementCodec.LieutenantReportLength} bytes, not {packet.Length}.");
        RequireAuthenticated(session);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 0362 (seq {BinaryPrimitives.ReadInt32BigEndian(packet[2..])}): " +
            "no reply (the client sets no latch for it).");
        return GameProtocolResult.None;
    }

    private static GameProtocolResult Refused(GameSessionContext session, int sequence, Settlement offered, string why)
    {
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Reward panel 035D (seq {sequence}): quest {offered.QuestId}, reward " +
            $"'{offered.RewardKey}' not settled: {why}; closed with {{seq, -1}}.");
        return GameProtocolResult.One(SettlementCodec.Close(sequence));
    }

    private static string Describe(IReadOnlyList<ushort> pieces) => pieces.Count == 0
        ? "no item"
        : $"Items Acquired {string.Join(", ", pieces.GroupBy(piece => piece).Select(group => $"{group.Key} x{group.Count()}"))}";

    private static string EvaluationName(byte evaluation) => evaluation switch
    {
        0 => "Unfulfilled",
        1 => "Failed",
        2 => "E",
        3 => "D",
        4 => "C",
        5 => "B",
        6 => "A",
        _ => "S",
    };

    private static void RequireAuthenticated(GameSessionContext session)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0)
            throw new InvalidDataException("Game operation requires an authenticated character.");
    }

    /// <summary>A settlement whose windows were shown: the pieces listed, the stack sent and the token (wire 24..27).</summary>
    private sealed record Shown(Settlement Settlement, CharacterProgressIdentity Identity, uint Token, IReadOnlyList<ushort> Pieces,
        byte Stack, bool InventorySent);

    private sealed class SessionState
    {
        public readonly Lock Gate = new();
        public Settlement? Offered;
        public Shown? Open;
        public uint Tokens;
        public (string Key, bool Empty)? LastShown;
    }
}
