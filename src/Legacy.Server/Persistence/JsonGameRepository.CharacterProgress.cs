using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The progress records of the JSON storage.</summary>
public sealed partial class JsonGameRepository
{
    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<Domain.CharacterProgress>? CharacterProgress { get; set; }
    }

    private ProgressRecords? _progress;

    /// <summary>This storage's progress records.</summary>
    internal ICharacterProgressRepository Progress => _progress ??= new ProgressRecords(this);

    /// <summary>Under <c>_gate</c>: the index of the character with <paramref name="identity"/>, or −1.</summary>
    private int CharacterIndexOf(CharacterProgressIdentity identity) =>
        _state.Characters.FindIndex(item => item.AccountId == identity.AccountId && item.Id == identity.CharacterId &&
            item.CreatedAt == identity.CharacterCreatedAt);

    /// <summary>Under <c>_gate</c>: the stored record of <paramref name="identity"/>, or null.</summary>
    private Domain.CharacterProgress? ProgressOf(CharacterProgressIdentity identity) =>
        _state.CharacterProgress?.FirstOrDefault(item => item is not null && item.AccountId == identity.AccountId &&
            item.CharacterId == identity.CharacterId && item.CharacterCreatedAt == identity.CharacterCreatedAt);

    /// <summary>
    /// Under <c>_gate</c>: the list with <paramref name="record"/> in place of every record of its account and character id.
    /// </summary>
    private List<Domain.CharacterProgress> WithProgress(Domain.CharacterProgress record) =>
        (_state.CharacterProgress ?? []).Where(item => item is not null &&
            (item.AccountId != record.AccountId || item.CharacterId != record.CharacterId)).Append(record).ToList();

    /// <summary>
    /// Under <c>_gate</c>: the character's stored gold, Legacy Points and items (the saved values, never a testing view).
    /// </summary>
    private CharacterEconomy StoredEconomyOf(Character character)
    {
        var record = _state.CharacterEconomies?.FirstOrDefault(item => item is not null &&
            item.AccountId == character.AccountId && item.CharacterId == character.Id && item.CharacterCreatedAt == character.CreatedAt);
        if (Legacy.Server.Configuration.ProgressionRules.Retail) return record is null ? Legacy.Server.Game.Scenario.RetailSheet.Economy : Snapshot(record); else
        return record is null ? CharacterEconomy.Starting : Snapshot(record);
    }

    /// <summary>A copy that shares no list with the stored record, its lists bounded.</summary>
    private static Domain.CharacterProgress ProgressCopy(Domain.CharacterProgress record)
    {
        var domestic = (record.Domestic ?? []).Take(Domain.CharacterProgress.DomesticSkills)
            .Select(skill => skill ?? new DomesticSkill(0, 0, 0)).ToList();
        while (domestic.Count < Domain.CharacterProgress.DomesticSkills)
            domestic.Add(new DomesticSkill(0, 0, 0));
        return record with
        {
            Domestic = domestic.AsReadOnly(),
            MusouBoard = record.MusouBoard ?? MusouBoardState.None,
            ActiveQuests = Array.AsReadOnly((record.ActiveQuests ?? []).Where(quest => quest is not null)
                .Take(Domain.CharacterProgress.MaximumActiveQuests).ToArray()),
            QuestHistory = Array.AsReadOnly((record.QuestHistory ?? []).Where(entry => entry is not null)
                .DistinctBy(entry => entry.QuestId).Take(Domain.CharacterProgress.MaximumQuestId).ToArray()),
            AppliedRewardKeys = Array.AsReadOnly((record.AppliedRewardKeys ?? []).Where(key => !string.IsNullOrEmpty(key))
                .TakeLast(Domain.CharacterProgress.RewardKeysKept).ToArray()),
            OldCoins = record.OldCoins is null ? null : Array.AsReadOnly(record.OldCoins.Where(coin => coin is not null &&
                    coin.CoinId is > 0 and <= Domain.CharacterProgress.OldCoinKinds && coin.Count is > 0 and <= Domain.CharacterProgress.OldCoinLimit)
                .DistinctBy(coin => coin.CoinId).Take(Domain.CharacterProgress.OldCoinKinds).ToArray()),
        };
    }

    /// <summary>
    /// The shelf with <paramref name="added"/>: a kind held gets the count added up to 255, a new kind takes the next place.
    /// </summary>
    private static IReadOnlyList<OldCoinStack> WithCoins(IReadOnlyList<OldCoinStack>? shelf, IReadOnlyList<OldCoinStack> added)
    {
        var coins = (shelf ?? []).ToList();
        foreach (var coin in added)
        {
            var at = coins.FindIndex(held => held.CoinId == coin.CoinId);
            if (at >= 0)
                coins[at] = coins[at] with { Count = Math.Min(coins[at].Count + coin.Count, Domain.CharacterProgress.OldCoinLimit) };
            else if (coins.Count < Domain.CharacterProgress.OldCoinKinds)
                coins.Add(coin);
        }
        return coins.AsReadOnly();
    }

    /// <summary>The progress records over the state of <paramref name="owner"/> (its lock, its save, its economy).</summary>
    private sealed class ProgressRecords(JsonGameRepository owner) : ICharacterProgressRepository
    {
        public Domain.CharacterProgress? GetProgress(int accountId, int characterId)
        {
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                var character = owner._state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
                return character is not null && owner.ProgressOf(CharacterProgressIdentity.Of(character)) is { } record
                    ? ProgressCopy(record)
                    : null;
            }
        }

        public Domain.CharacterProgress? EnsureProgress(CharacterProgressIdentity identity)
        {
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                if (owner.CharacterIndexOf(identity) < 0)
                    return null;
                if (owner.ProgressOf(identity) is { } stored)
                    return ProgressCopy(stored);
                var created = Domain.CharacterProgress.Starting(identity);
                var previous = owner._state.CharacterProgress;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(created);
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previous;
                    throw;
                }
                return ProgressCopy(created);
            }
        }

        public RewardResult TryApplyReward(CharacterProgressIdentity identity, string rewardKey, RewardGrant grant)
        {
            CheckKey(rewardKey);
            ArgumentNullException.ThrowIfNull(grant);
            grant.Check();
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                owner.RequireSupportedEconomyRevision();
                var index = owner.CharacterIndexOf(identity);
                if (index < 0)
                    return new(RewardOutcome.UnknownCharacter, null, null);
                var character = owner._state.Characters[index];
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
                var economy = owner.StoredEconomyOf(character);
                if (progress.AppliedRewardKeys.Contains(rewardKey, StringComparer.Ordinal))
                    return new(RewardOutcome.AlreadyApplied, progress, economy);
                var gold = economy.Gold + grant.GoldDelta;
                if (grant.GoldDelta > CharacterEconomy.MaximumGold || gold > CharacterEconomy.MaximumGold)
                    return new(RewardOutcome.GoldLimit, progress, economy);
                var newKinds = grant.Items.Count(item => economy.QuantityOf(item.ItemId) == 0);
                if (grant.Items.Any(item => (long)economy.QuantityOf(item.ItemId) + item.Quantity > item.StackMaximum) ||
                    newKinds > 0 && economy.OccupiedItemTypes + newKinds > grant.ItemTypeCapacity)
                    return new(RewardOutcome.NoRoom, progress, economy);
                var activeQuests = progress.ActiveQuests;
                var questAttempts = progress.QuestAttempts;
                if (grant.AcceptQuest is { } acceptedQuest && !activeQuests.Any(quest => quest.QuestId == acceptedQuest))
                {
                    if (activeQuests.Count >= Domain.CharacterProgress.MaximumActiveQuests)
                        return new(RewardOutcome.NoRoom, progress, economy);
                    questAttempts = checked(questAttempts + 1);
                    activeQuests = Array.AsReadOnly(activeQuests
                        .Append(new ActiveQuest(acceptedQuest, grant.QuestAcceptedAt!.Value, QuestState.Accepted, 0, questAttempts)).ToArray());
                }

                var honor = grant.HonorDelta >= 0
                    ? (uint)Math.Min((ulong)progress.Honor + (ulong)grant.HonorDelta, uint.MaxValue)
                    : (uint)Math.Max(0L, progress.Honor + grant.HonorDelta);
                var updated = progress with
                {
                    Honor = honor,
                    Fame = (ushort)Math.Min(progress.Fame + (long)grant.FameDelta, ushort.MaxValue),
                    Status = grant.Status ?? progress.Status,
                    StatusTitle = grant.StatusTitle ?? progress.StatusTitle,
                    Officer = grant.Officer ?? progress.Officer,
                    FirstBattleEvaluation = grant.FirstBattleEvaluation ?? progress.FirstBattleEvaluation,
                    Stage = grant.Stage ?? progress.Stage,
                    FirstBattleKnockouts = grant.FirstBattleKnockouts ?? progress.FirstBattleKnockouts,
                    FirstBattleReportSettled = grant.FirstBattleReportSettled ?? progress.FirstBattleReportSettled,
                    OldCoins = grant.OldCoins.Count == 0 ? progress.OldCoins : WithCoins(progress.OldCoins, grant.OldCoins),
                    DojoEnrolled = grant.DojoEnrolled ?? progress.DojoEnrolled,
                    MusouBoard = grant.MusouBoardHeld == true && !progress.MusouBoard.Held ? progress.MusouBoard with { Held = true } : progress.MusouBoard,
                    ActiveQuests = activeQuests,
                    QuestAttempts = questAttempts,
                    AppliedRewardKeys = Array.AsReadOnly(progress.AppliedRewardKeys.Append(rewardKey)
                        .TakeLast(Domain.CharacterProgress.RewardKeysKept).ToArray()),
                };
                // testing.progression retail: the Stage only forward and the Status never below the stored one
                // (Game.Scenario.ProgressForward).
                if (Legacy.Server.Configuration.ProgressionRules.Retail) updated = Legacy.Server.Game.Scenario.ProgressForward.Apply(progress, updated);
                // testing.progression retail: a quest's personal domestic gains, in the same save (Game.Scenario.DomesticGains).
                if (Legacy.Server.Configuration.ProgressionRules.Retail && grant.DomesticGains.Count > 0) updated = updated with { Domestic = Legacy.Server.Game.Scenario.DomesticGains.Apply(progress.Domestic, grant.DomesticGains) };
                CharacterEconomyRecord? economyRecord = null;
                if (grant.GoldDelta != 0 || grant.Items.Count > 0)
                {
                    var items = economy.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList();
                    foreach (var line in grant.Items)
                    {
                        var at = items.FindIndex(item => item.ItemId == line.ItemId);
                        if (at < 0) items.Add(new(line.ItemId, line.Quantity));
                        else items[at] = items[at] with { Quantity = items[at].Quantity + line.Quantity };
                    }
                    items.Sort((left, right) => left.ItemId.CompareTo(right.ItemId));
                    economyRecord = new CharacterEconomyRecord(identity.AccountId, identity.CharacterId, identity.CharacterCreatedAt,
                        gold, items, economy.LegacyPoints);
                }
                var previousProgress = owner._state.CharacterProgress;
                var previousEconomies = owner._state.CharacterEconomies;
                var previousRevision = owner._state.EconomyRevision;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(updated);
                    if (economyRecord is not null)
                    {
                        owner._state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                            (item.AccountId != identity.AccountId || item.CharacterId != identity.CharacterId)).Append(economyRecord).ToList();
                        owner._state.EconomyRevision = CurrentEconomyRevision;
                    }
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previousProgress;
                    owner._state.CharacterEconomies = previousEconomies;
                    owner._state.EconomyRevision = previousRevision;
                    throw;
                }
                return new(RewardOutcome.Applied, ProgressCopy(updated), economyRecord is null ? economy : Snapshot(economyRecord));
            }
        }

        public QuestAcceptResult TryAcceptQuest(CharacterProgressIdentity identity, ushort questId, DateTimeOffset acceptedAt)
        {
            if (questId is 0 or > Domain.CharacterProgress.MaximumQuestId)
                throw new ArgumentOutOfRangeException(nameof(questId), $"A quest id is 1..{Domain.CharacterProgress.MaximumQuestId}.");
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                if (owner.CharacterIndexOf(identity) < 0)
                    return new(QuestAcceptOutcome.UnknownCharacter, null);
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
                if (progress.ActiveQuests.Any(quest => quest.QuestId == questId))
                    return new(QuestAcceptOutcome.AlreadyActive, progress);
                if (progress.ActiveQuests.Count >= Domain.CharacterProgress.MaximumActiveQuests)
                    return new(QuestAcceptOutcome.Full, progress);
                var attempt = checked(progress.QuestAttempts + 1);
                var updated = progress with
                {
                    ActiveQuests = Array.AsReadOnly(progress.ActiveQuests
                        .Append(new ActiveQuest(questId, acceptedAt, QuestState.Accepted, 0, attempt)).ToArray()),
                    QuestAttempts = attempt,
                };
                var previous = owner._state.CharacterProgress;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(updated);
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previous;
                    throw;
                }
                return new(QuestAcceptOutcome.Accepted, ProgressCopy(updated));
            }
        }

        private static void CheckKey(string rewardKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rewardKey);
            if (rewardKey.Length > Domain.CharacterProgress.MaximumRewardKeyLength)
                throw new ArgumentException($"A reward key is at most {Domain.CharacterProgress.MaximumRewardKeyLength} characters.", nameof(rewardKey));
        }
    }
}
