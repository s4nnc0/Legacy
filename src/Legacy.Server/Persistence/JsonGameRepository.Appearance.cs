using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : ICharacterAppearanceRepository
{
    // Keyed by the character's creation time as well, so a reused character id never inherits a saved look.
    private sealed record SavedAppearanceRecord(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt,
        byte BodyType, short Face, short Hairstyle, byte Personality, short SkinColor, short HairColor, short EyeColor);

    private sealed partial class State
    {
        public List<SavedAppearanceRecord>? SavedAppearances { get; set; }
    }

    public AppearanceChangeResult ChangeAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        AppearanceChange change, long legacyPointCost, bool saveForMakeUp)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentOutOfRangeException.ThrowIfNegative(legacyPointCost);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = _state.Characters.FindIndex(item => item.AccountId == accountId && item.Id == characterId &&
                item.CreatedAt == characterCreatedAt);
            if (index < 0) return new(AppearanceChangeOutcome.UnknownCharacter, null, null);
            var previous = _state.Characters[index];
            var economy = EconomyOf(previous);
            if (legacyPointCost > economy.LegacyPoints)
                return new(AppearanceChangeOutcome.InsufficientLegacyPoints, SnapshotCharacter(previous), economy);

            var previousEconomies = _state.CharacterEconomies;
            var previousRevision = _state.EconomyRevision;
            var previousSaved = _state.SavedAppearances;
            var changed = previous with
            {
                BodyType = change.BodyType, Face = change.Face, Hairstyle = change.Hairstyle, Personality = change.Personality,
                SkinColor = change.SkinColor, HairColor = change.HairColor, EyeColor = change.EyeColor,
                SavedAt = CurrentUnixTimeSeconds(),
            };
            try
            {
                _state.Characters[index] = changed;
                if (legacyPointCost > 0)
                {
                    var record = new CharacterEconomyRecord(accountId, characterId, characterCreatedAt, economy.Gold,
                        economy.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList(),
                        economy.LegacyPoints - legacyPointCost);
                    _state.CharacterEconomies = (previousEconomies ?? []).Where(item => item is not null &&
                        (item.AccountId != accountId || item.CharacterId != characterId)).Append(record).ToList();
                    _state.EconomyRevision = CurrentEconomyRevision;
                }
                if (saveForMakeUp)
                {
                    _state.SavedAppearances = (previousSaved ?? []).Where(item => item is not null &&
                        (item.AccountId != accountId || item.CharacterId != characterId))
                        .Append(new SavedAppearanceRecord(accountId, characterId, characterCreatedAt, previous.BodyType, previous.Face,
                            previous.Hairstyle, previous.Personality, previous.SkinColor, previous.HairColor, previous.EyeColor))
                        .ToList();
                }
                Save();
            }
            catch
            {
                _state.Characters[index] = previous;
                _state.CharacterEconomies = previousEconomies;
                _state.EconomyRevision = previousRevision;
                _state.SavedAppearances = previousSaved;
                throw;
            }
            return new(AppearanceChangeOutcome.Changed, SnapshotCharacter(changed), EconomyOf(changed));
        }
    }

    public AppearanceChange? GetSavedAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt)
    {
        lock (_gate)
        {
            var record = _state.SavedAppearances?.FirstOrDefault(item => item is not null && item.AccountId == accountId &&
                item.CharacterId == characterId && item.CharacterCreatedAt == characterCreatedAt);
            return record is null ? null : new AppearanceChange(record.BodyType, record.Face, record.Hairstyle, record.Personality,
                record.SkinColor, record.HairColor, record.EyeColor);
        }
    }
}
