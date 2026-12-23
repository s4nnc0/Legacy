using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// The characters of a name and a creation on a name and an origin (<see cref="NameOrigins"/>); the file's format is unchanged.
/// </summary>
public sealed partial class JsonGameRepository
{
    internal IReadOnlyList<NameHolder>? NameHolders(string name)
    {
        if (!IsValidCharacterName(name))
            return null;
        lock (_gate)
        {
            return [.. _state.Characters
                .Where(character => string.Equals(character.Name, name, StringComparison.OrdinalIgnoreCase))
                .Take(NameOrigins.MaximumHolders)
                .Select(character => new NameHolder(character.AccountId, character.Id, character.Name, character.Origin, character.ServerId))];
        }
    }

    internal Character? CreateAtOrigin(int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        CreateCharacter(accountId, appearance, maximumCharacters, atOrigin: true);

    private static bool AtAnotherOrigin(Character character, CharacterAppearance appearance) =>
        Game.NameOrigin.Of(character.Origin, character.ServerId) != appearance.Origin;
}
