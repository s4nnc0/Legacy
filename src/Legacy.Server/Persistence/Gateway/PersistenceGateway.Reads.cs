using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    public Character? GetCharacter(int accountId, int characterId)
    {
        if (_records is null)
            return _inner.GetCharacter(accountId, characterId);
        if (!_bypass)
            return _records.Get(accountId, characterId);
        _metrics.BypassRead();
        return _inner.GetCharacter(accountId, characterId);
    }

    /// <summary>The same answer as <see cref="GetCharacter"/>: there is one read model, and this is it.</summary>
    public Character? GetCachedCharacter(int accountId, int characterId) => _records is null && _inner is ICharacterRecordCache own
        ? own.GetCachedCharacter(accountId, characterId)
        : GetCharacter(accountId, characterId);

    public Account? Authenticate(string username, string password) => _inner.Authenticate(username, password);

    public Account CreateAccount(string username, string password) => _inner.CreateAccount(username, password);

    public bool SetEulaAccepted(int accountId) => _inner.SetEulaAccepted(accountId);

    public IReadOnlyList<Character> GetCharacters(int accountId) => _inner.GetCharacters(accountId);

    public bool IsCharacterOwnedBy(int accountId, int characterId) => _inner.IsCharacterOwnedBy(accountId, characterId);

    public bool IsCharacterNameAvailable(string name) => _inner.IsCharacterNameAvailable(name);

    public CharacterEconomy? GetEconomy(int accountId, int characterId)
    {
        using var request = Barrier(characterId);
        return _economy.GetEconomy(accountId, characterId);
    }

    public AppearanceChange? GetSavedAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt) =>
        _looks.GetSavedAppearance(accountId, characterId, characterCreatedAt);

    public ArenaRecord? GetArenaRecord(int accountId, int characterId, byte mode = 16)
    {
        using var request = Barrier(characterId);
        return _arena.GetArenaRecord(accountId, characterId, mode);
    }

    public bool HasArenaReceipt(Guid matchId) => _arena.HasArenaReceipt(matchId);

    public IReadOnlyList<ArenaMatchReceipt> GetRecentArenaReceipts(int accountId, int characterId,
        IReadOnlyCollection<byte> modes, int count)
    {
        using var request = Barrier(characterId);
        return _history.GetRecentArenaReceipts(accountId, characterId, modes, count);
    }

    public CampaignRecord? GetCampaignRecord(int accountId, int characterId)
    {
        using var request = Barrier(characterId);
        return _campaign.GetCampaignRecord(accountId, characterId);
    }

    public bool IsHouseIntroductionCompleted(int accountId, int characterId) =>
        _house.IsHouseIntroductionCompleted(accountId, characterId);

    public bool IsRulerGreetingCompleted(int accountId, int characterId) =>
        _outdoor.IsRulerGreetingCompleted(accountId, characterId);
}
