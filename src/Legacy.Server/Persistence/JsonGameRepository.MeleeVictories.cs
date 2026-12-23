using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The Melee victories of <see cref="MeleeVictories"/> from the records in memory; the file is neither read nor written.</summary>
public sealed partial class JsonGameRepository
{
    internal IReadOnlyList<MeleeVictor> MeleeVictors()
    {
        Character[] characters;
        ArenaRecord?[] records;
        // Only the two lists are copied here; their entries never change.
        lock (_gate)
        {
            if (_state.ArenaRecords is not { Count: > 0 } held)
                return [];
            records = [.. held];
            characters = [.. _state.Characters];
        }
        var owners = characters.ToDictionary(character => (character.AccountId, character.Id));
        var victors = new Dictionary<int, MeleeVictor>();
        foreach (var record in records)
        {
            // A record belongs to the character of its creation time only (GetArenaRecord): a later character of the id starts at 0.
            if (record is null || record.Mode != MeleeVictories.Mode ||
                !owners.TryGetValue((record.AccountId, record.CharacterId), out var owner) || record.CharacterCreatedAt != owner.CreatedAt)
                continue;
            victors.TryAdd(owner.Id, new MeleeVictor(owner.Id, owner.Force, owner.Name, owner.Origin, owner.ServerId, record.Victories));
        }
        return [.. victors.Values.Where(victor => victor.Victories > 0).OrderByDescending(victor => victor.Victories)
            .ThenBy(victor => victor.CharacterId).Take(MeleeVictories.MaximumRows)];
    }
}
