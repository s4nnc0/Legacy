using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>
/// The layer's part of <c>testing.persistence: failFast</c>; the time limits and the breaker themselves are the storage's
/// (<see cref="PostgresGameRepository.UseTimeouts"/>, <see cref="StorageBreaker"/>).
/// </summary>
public sealed partial class PersistenceGateway
{
    /// <summary>A trade of a town panel.</summary>
    private T Trade<T>(string call, int characterId, Func<T> trade)
    {
        if (!_failFast)
            return trade();
        try
        {
            return trade();
        }
        catch (Exception exception) when (exception is not (IOException or UnauthorizedAccessException or ArgumentException or
                                              OutOfMemoryException))
        {
            var text = $"{exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}";
            ConsoleLog.Error($"Storage: {call} for character {characterId} failed ({text}); the panel answers its failure reply.");
            throw new IOException($"Storage: {call} failed ({text}).", exception);
        }
    }

    /// <summary>
    /// Before a write that drops a character: while the breaker refuses, <see cref="IOException"/> here, outside the write's try, so
    /// nothing is dropped for a call that never reached the storage.
    /// </summary>
    private void Admit() => _breaker?.ThrowIfRefusing();

    /// <summary>
    /// Work of the start (the release of the testing arsenal, before any listener) and the background read of the Battle Results list
    /// (<see cref="MeleeVictories"/>).
    /// </summary>
    private T AtStart<T>(Func<T> work) =>
        _failFast && _inner is PostgresGameRepository postgres ? postgres.Patiently(work) : work();

    /// <summary>A write of a battle's end (the Arena receipt and records, the weapon wear, the Campaign record, First Battle).</summary>
    private T AfterBattle<T>(Func<T> write) =>
        _failFast && _inner is PostgresGameRepository postgres ? postgres.AsBefore(write) : write();
}
