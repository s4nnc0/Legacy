namespace Legacy.Server.Persistence;

/// <summary>
/// What <see cref="JsonGameRepository.GrantLegacyPoints"/> did: the character, its Legacy Points before, those given and after.
/// </summary>
internal sealed record LegacyPointsGrant(string Character, int CharacterId, long Before, long Granted, long After);

/// <summary>
/// The JSON storage's grant of Legacy Points by a character's name, for the command <c>points-grant</c>
/// (<see cref="Runtime.ProgressionAdminCommands"/>).
/// </summary>
public sealed partial class JsonGameRepository
{
    internal LegacyPointsGrant? GrantLegacyPoints(string characterName, long amount, long ceiling, int characterId = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        ArgumentOutOfRangeException.ThrowIfNegative(ceiling);
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var character = _state.Characters.FirstOrDefault(item => characterId != 0 ? item.Id == characterId :
                string.Equals(item.Name, characterName, StringComparison.OrdinalIgnoreCase));
            if (character is null)
                return null;
            var current = EconomyOf(character);
            var after = current.LegacyPoints >= ceiling ? current.LegacyPoints : Math.Min(current.LegacyPoints + amount, ceiling);
            if (after != current.LegacyPoints)
                Commit(new CharacterEconomyRecord(character.AccountId, character.Id, character.CreatedAt, current.Gold,
                    current.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList(), after));
            return new LegacyPointsGrant(character.Name, character.Id, current.LegacyPoints, after - current.LegacyPoints, after);
        }
    }
}
