using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The settlement of a quest record's House report in the JSON storage (<see cref="ISpoilsRepository"/>).</summary>
public sealed partial class JsonGameRepository
{
    private SpoilsRecords? _spoils;

    /// <summary>This storage's settlements of the quest records.</summary>
    internal ISpoilsRepository Spoils => _spoils ??= new SpoilsRecords(this);

    /// <summary>
    /// Whether <paramref name="owned"/> is an owned gear list the storage keeps: each piece of a part 0..4 whose catalog block (10 000 ids
    /// a part) it is in, never id 0.
    /// </summary>
    internal static bool IsValidOwnedGear(IReadOnlyList<OwnedGearPiece> owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        foreach (var piece in owned)
            if (piece is null || piece.CatalogId == 0 || piece.Part >= 5 || piece.CatalogId / 10_000 != piece.Part)
                return false;
        return true;
    }

    private static readonly byte[] GearParts = [0, 1, 2, 3, 4];

    internal static IReadOnlyList<OwnedGearPiece>? KeptOwnedGear(IReadOnlyList<ushort> worn, IReadOnlyList<OwnedGearPiece>? owned,
        IReadOnlyList<ushort> equipmentIds)
    {
        ArgumentNullException.ThrowIfNull(worn);
        ArgumentNullException.ThrowIfNull(equipmentIds);
        if (worn.Count != 5 || equipmentIds.Count != 5)
            throw new ArgumentException("Five worn ids and five new ones are required.", nameof(equipmentIds));
        var leaving = Enumerable.Range(0, 5).Where(part => worn[part] != 0 && worn[part] / 10_000 == part && equipmentIds[part] != worn[part]).ToArray();
        if (leaving.Length == 0)
            return null;
        if (owned is null)
            return Enumerable.Range(0, 5).Where(part => worn[part] != 0 && worn[part] / 10_000 == part)
                .Select(part => new OwnedGearPiece(GearParts[part], worn[part])).ToArray().AsReadOnly();
        var kept = owned.Where(piece => piece is not null).ToList();
        var added = false;
        foreach (var part in leaving)
        {
            if (kept.Any(piece => piece.Part == part && piece.CatalogId == worn[part]))
                continue;
            kept.Insert(kept.FindLastIndex(piece => piece.Part <= part) + 1, new OwnedGearPiece(GearParts[part], worn[part]));
            added = true;
        }
        return added ? kept.ToArray().AsReadOnly() : null;
    }

    private sealed class SpoilsRecords(JsonGameRepository owner) : ISpoilsRepository
    {
        public Character? TryWearOwned(CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds)
        {
            ArgumentNullException.ThrowIfNull(equipmentIds);
            if (equipmentIds.Count != 5)
                throw new ArgumentException("Five equipment IDs are required.", nameof(equipmentIds));
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                var index = owner.CharacterIndexOf(identity);
                if (index < 0)
                    return null;
                var character = owner._state.Characters[index];
                var stored = owner.ProgressOf(identity);
                var worn = new[] { character.HeadEquipmentId, character.TorsoEquipmentId, character.ArmsEquipmentId, character.LegsEquipmentId, character.CapeEquipmentId };
                var owned = KeptOwnedGear(worn, stored?.OwnedGear, equipmentIds);
                if (owned is not null && !IsValidOwnedGear(owned))
                    throw new InvalidDataException($"Character {identity.CharacterId}'s owned gear is not a list the storage keeps.");
                var dressed = character with
                {
                    HeadEquipmentId = equipmentIds[0],
                    TorsoEquipmentId = equipmentIds[1],
                    ArmsEquipmentId = equipmentIds[2],
                    LegsEquipmentId = equipmentIds[3],
                    CapeEquipmentId = equipmentIds[4],
                    SavedAt = CurrentUnixTimeSeconds(),
                };
                var previousProgress = owner._state.CharacterProgress;
                try
                {
                    owner._state.Characters[index] = dressed;
                    if (owned is not null)
                        owner._state.CharacterProgress = owner.WithProgress((stored is null ? Domain.CharacterProgress.Starting(identity) : ProgressCopy(stored)) with { OwnedGear = owned });
                    owner.Save();
                }
                catch
                {
                    owner._state.Characters[index] = character;
                    owner._state.CharacterProgress = previousProgress;
                    throw;
                }
                return SnapshotCharacter(dressed);
            }
        }

        public SpoilsResult TrySettle(CharacterProgressIdentity identity, string key,
            Func<QuestBattleRecord, Domain.CharacterProgress, CharacterEconomy, Character, SpoilsGrant> decide)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(decide);
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                owner.RequireSupportedEconomyRevision();
                var index = owner.CharacterIndexOf(identity);
                if (index < 0)
                    return new(SpoilsOutcome.UnknownCharacter, null, null, null);
                var character = owner._state.Characters[index];
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
                var economy = owner.StoredEconomyOf(character);
                var records = (progress.QuestBattles ?? []).ToArray();
                var at = Array.FindIndex(records, record => record is not null && !record.Reported &&
                    string.Equals(record.Key, key, StringComparison.Ordinal));
                if (at < 0)
                    return new(SpoilsOutcome.NotPending, progress, economy, null);
                var grant = decide(records[at], progress, economy, character) ?? throw new InvalidOperationException("The spoils' decision gave nothing.");
                ArgumentNullException.ThrowIfNull(grant.Coins);
                ArgumentNullException.ThrowIfNull(grant.Items);
                if (grant.Coins.Any(coin => coin is null || coin.CoinId is 0 or > Domain.CharacterProgress.OldCoinKinds || coin.Count <= 0) ||
                    grant.Coins.Select(coin => coin.CoinId).Distinct().Count() != grant.Coins.Count ||
                    grant.Items.Any(item => item is null || item.ItemId == 0 || item.Quantity <= 0) ||
                    grant.Items.Select(item => item.ItemId).Distinct().Count() != grant.Items.Count)
                    throw new ArgumentException("The spoils give each coin and each item once, with a count.", nameof(decide));
                ArgumentNullException.ThrowIfNull(grant.RemovedWeapons);
                ArgumentNullException.ThrowIfNull(grant.AddedWeapons);
                if (grant.RemovedWeapons.Contains(character.EquippedWeaponInstanceId) ||
                    grant.RemovedWeapons.Any(id => character.Weapons.All(weapon => weapon.Id != id)) || grant.AddedWeapons.Any(weapon => weapon is null))
                    throw new ArgumentException("The spoils remove only weapons the character holds, never the equipped one.", nameof(decide));
                if (grant.OwnedGear is { } gear && !IsValidOwnedGear(gear))
                    throw new ArgumentException("The spoils' owned gear names each piece once with its part, never id 0.", nameof(decide));
                records[at] = records[at] with { Reported = true };
                var updated = progress with
                {
                    OwnedGear = grant.OwnedGear ?? progress.OwnedGear,
                    OldCoins = grant.Coins.Count == 0 ? progress.OldCoins : WithCoins(progress.OldCoins, grant.Coins),
                    QuestBattles = Array.AsReadOnly(records),
                };
                var items = grant.Items.OrderBy(item => item.ItemId).Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList();
                var economyRecord = new CharacterEconomyRecord(identity.AccountId, identity.CharacterId, identity.CharacterCreatedAt,
                    economy.Gold, items, economy.LegacyPoints);
                var previousProgress = owner._state.CharacterProgress;
                var previousEconomies = owner._state.CharacterEconomies;
                var previousRevision = owner._state.EconomyRevision;
                var previousNextId = owner._state.NextWeaponInstanceId;
                try
                {
                    if (grant.RemovedWeapons.Count > 0 || grant.AddedWeapons.Count > 0)
                    {
                        // The Armory discards first, then the weapons acquired.
                        var kept = character.Weapons.Where(weapon => !grant.RemovedWeapons.Contains(weapon.Id));
                        var added = grant.AddedWeapons.Select(weapon => (weapon with { Id = AllocateWeaponInstanceId(owner._state) }).Validate()).ToArray();
                        owner._state.Characters[index] = NormalizeCharacterWeaponInventory(character with
                        {
                            Weapons = Array.AsReadOnly(kept.Concat(added).OrderBy(weapon => weapon.Id).ToArray()),
                            SavedAt = CurrentUnixTimeSeconds(),
                        });
                    }
                    owner._state.CharacterProgress = owner.WithProgress(updated);
                    owner._state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                        (item.AccountId != identity.AccountId || item.CharacterId != identity.CharacterId)).Append(economyRecord).ToList();
                    owner._state.EconomyRevision = CurrentEconomyRevision;
                    owner.Save();
                }
                catch
                {
                    owner._state.Characters[index] = character;
                    owner._state.NextWeaponInstanceId = previousNextId;
                    owner._state.CharacterProgress = previousProgress;
                    owner._state.CharacterEconomies = previousEconomies;
                    owner._state.EconomyRevision = previousRevision;
                    throw;
                }
                return new(SpoilsOutcome.Settled, ProgressCopy(updated), Snapshot(economyRecord), grant);
            }
        }

        public SpoilsResult TrySettleItems(CharacterProgressIdentity identity, string key, Func<Domain.CharacterProgress, CharacterEconomy, SpoilsGrant> decide)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(decide);
            CharacterProgressStore.Count();
            lock (owner._gate)
            {
                owner.RequireSupportedEconomyRevision();
                var index = owner.CharacterIndexOf(identity);
                if (index < 0)
                    return new(SpoilsOutcome.UnknownCharacter, null, null, null);
                var character = owner._state.Characters[index];
                var progress = owner.ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
                var economy = owner.StoredEconomyOf(character);
                if (progress.AppliedRewardKeys.Contains(key, StringComparer.Ordinal))
                    return new(SpoilsOutcome.NotPending, progress, economy, null);
                var grant = decide(progress, economy) ?? throw new InvalidOperationException("The panel's decision gave nothing.");
                ArgumentNullException.ThrowIfNull(grant.Items);
                if (grant.Coins.Count > 0 || grant.RemovedWeapons.Count > 0 || grant.AddedWeapons.Count > 0 || grant.OwnedGear is not null ||
                    grant.Items.Any(item => item is null || item.ItemId == 0 || item.Quantity <= 0) ||
                    grant.Items.Select(item => item.ItemId).Distinct().Count() != grant.Items.Count)
                    throw new ArgumentException("A panel's items give each item once, with a count, and nothing else.", nameof(decide));
                var updated = progress with
                {
                    AppliedRewardKeys = Array.AsReadOnly(progress.AppliedRewardKeys.Append(key).TakeLast(Domain.CharacterProgress.RewardKeysKept).ToArray()),
                };
                var items = grant.Items.OrderBy(item => item.ItemId).Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList();
                var economyRecord = new CharacterEconomyRecord(identity.AccountId, identity.CharacterId, identity.CharacterCreatedAt,
                    economy.Gold, items, economy.LegacyPoints);
                var previousProgress = owner._state.CharacterProgress;
                var previousEconomies = owner._state.CharacterEconomies;
                var previousRevision = owner._state.EconomyRevision;
                try
                {
                    owner._state.CharacterProgress = owner.WithProgress(updated);
                    owner._state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                        (item.AccountId != identity.AccountId || item.CharacterId != identity.CharacterId)).Append(economyRecord).ToList();
                    owner._state.EconomyRevision = CurrentEconomyRevision;
                    owner.Save();
                }
                catch
                {
                    owner._state.CharacterProgress = previousProgress;
                    owner._state.CharacterEconomies = previousEconomies;
                    owner._state.EconomyRevision = previousRevision;
                    throw;
                }
                return new(SpoilsOutcome.Settled, ProgressCopy(updated), Snapshot(economyRecord), grant);
            }
        }
    }
}
