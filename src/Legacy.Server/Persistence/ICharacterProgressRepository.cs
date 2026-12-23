using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Persistence;

public interface ICharacterProgressRepository
{
    /// <summary>
    /// The record of the character as it is now (its id and current creation time); null without one or without the character.
    /// </summary>
    CharacterProgress? GetProgress(int accountId, int characterId);

    CharacterProgress? EnsureProgress(CharacterProgressIdentity identity);

    RewardResult TryApplyReward(CharacterProgressIdentity identity, string rewardKey, RewardGrant grant);

    QuestAcceptResult TryAcceptQuest(CharacterProgressIdentity identity, ushort questId, DateTimeOffset acceptedAt);
}

/// <summary>Where the progress records of a storage are (<see cref="ICharacterProgressRepository"/>).</summary>
public static class CharacterProgressStore
{
    private static long s_calls;

    internal static void Count() => Interlocked.Increment(ref s_calls);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IGameRepository, ICharacterProgressRepository> Forwarded = new();

    /// <summary>The progress records of <paramref name="repository"/>; null when it keeps none.</summary>
    public static ICharacterProgressRepository? Of(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.Progress,
        JsonGameRepository json => json.Progress,
        _ => Forwarded.TryGetValue(repository, out var forwarded) ? forwarded : null,
    };
}
