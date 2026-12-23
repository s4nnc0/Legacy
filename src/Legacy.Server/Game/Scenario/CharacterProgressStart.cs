using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// A new character's progress record, made right after its creation (03:01) under <see cref="ProgressionTestingRule.Retail"/>:
/// <see cref="CharacterProgress.Starting"/>, saved by the storage.
/// </summary>
public static class CharacterProgressStart
{
    /// <summary>The created character, unchanged; under retail its progress record is made first.</summary>
    public static Character? Apply(IGameRepository repository, Character? created)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!ProgressionRules.Retail || created is null)
            return created;
        if (CharacterProgressStore.Of(repository) is not { } store)
        {
            ConsoleLog.Warning($"Progression: the storage {repository.GetType().Name} keeps no progress records; character " +
                $"'{created.Name}' (ID {created.Id}) has none.");
            return created;
        }
        try
        {
            var progress = store.EnsureProgress(CharacterProgressIdentity.Of(created));
            if (progress is null)
                ConsoleLog.Warning($"Progression: character '{created.Name}' (ID {created.Id}) was not found for its progress record.");
            else
                ConsoleLog.Info($"Progression: character '{created.Name}' (ID {created.Id}) starts with Honor {progress.Honor}, " +
                    $"Status {progress.Status}, Fame {progress.Fame}, domestic skills " +
                    $"{string.Join("/", progress.Domestic.Select(skill => skill.Level))}.");
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Progression: the progress record of character '{created.Name}' (ID {created.Id}) was not stored " +
                $"({failure.GetType().Name}: {failure.Message}); its first use makes it.");
        }
        return created;
    }
}
