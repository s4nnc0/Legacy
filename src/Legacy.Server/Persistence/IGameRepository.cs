using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public interface IGameRepository
{
    Account? Authenticate(string username, string password);
    Account CreateAccount(string username, string password);
    bool SetEulaAccepted(int accountId);
    IReadOnlyList<Character> GetCharacters(int accountId);
    Character? GetCharacter(int accountId, int characterId);
    bool IsCharacterOwnedBy(int accountId, int characterId);
    Character? EnsureCharacterHasWeapon(
        int accountId,
        int characterId,
        ushort weaponCatalogId,
        byte catalogRank);
    Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId);
    Character? UpdateCharacterEquipment(
        int accountId,
        int characterId,
        IReadOnlyList<ushort> equipmentIds);
    Character? UpdateHouseFurniture(
        int accountId,
        int characterId,
        IReadOnlyList<HouseFurnitureItem> items);
    Character? MarkFirstBattleCompleted(int accountId, int characterId);
    bool IsCharacterNameAvailable(string name);
    Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters);
    bool DeleteCharacter(int accountId, int characterId);
}
