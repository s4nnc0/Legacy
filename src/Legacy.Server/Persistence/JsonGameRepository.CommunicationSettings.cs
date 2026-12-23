using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// The Communication Settings of the JSON storage (<see cref="CommunicationSettingsStore"/>): one record per character, keyed by its
/// creation time as well, so a reused character id never inherits one.
/// </summary>
public sealed partial class JsonGameRepository
{
    private sealed record CommunicationSettingsRecord(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, CommunicationValues Values);

    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CommunicationSettingsRecord>? CommunicationSettings { get; set; }
    }

    internal CommunicationValues? CommunicationSettingsOf(FriendKey key)
    {
        lock (_gate)
            return StoredCharacter(key) is { } owner ? SettingsRecord(owner)?.Values : null;
    }

    internal CommunicationSettingsOutcome SaveCommunicationSettings(FriendKey key, CommunicationValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        lock (_gate)
        {
            if (StoredCharacter(key) is not { } owner)
                return CommunicationSettingsOutcome.UnknownCharacter;
            if ((SettingsRecord(owner)?.Values ?? CommunicationValues.Default) == values)
                return CommunicationSettingsOutcome.Unchanged;
            var previous = _state.CommunicationSettings;
            try
            {
                var characters = CharacterIndex();
                _state.CommunicationSettings = [.. (previous ?? []).Where(record => record is not null && record.CharacterId != owner.Id &&
                        characters.TryGetValue(record.CharacterId, out var other) && Holds(record, other)),
                    new CommunicationSettingsRecord(owner.AccountId, owner.Id, owner.CreatedAt, values)];
                Save();
            }
            catch
            {
                _state.CommunicationSettings = previous;
                throw;
            }
            return CommunicationSettingsOutcome.Applied;
        }
    }

    private CommunicationSettingsRecord? SettingsRecord(Character owner) =>
        _state.CommunicationSettings?.FirstOrDefault(record => record is { Values: not null } && Holds(record, owner));

    private static bool Holds(CommunicationSettingsRecord record, Character owner) =>
        record.AccountId == owner.AccountId && record.CharacterId == owner.Id && record.CharacterCreatedAt == owner.CreatedAt;

    /// <summary>
    /// The settings and the shares of a deleted character leave the lists with it, in the same save; without one nothing changes.
    /// </summary>
    private void DropCommunication(int characterId)
    {
        _state.CommunicationSettings?.RemoveAll(record => record is null || record.CharacterId == characterId);
        _state.FriendSharing?.RemoveAll(record => record is null || record.CharacterId == characterId || record.FriendCharacterId == characterId);
    }
}
