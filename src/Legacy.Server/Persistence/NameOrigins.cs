using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>A stored character of a name: its account, id, name, origin and server id as stored.</summary>
public sealed record NameHolder(int AccountId, int CharacterId, string Name, short Origin, int ServerId);

internal static class NameOrigins
{
    /// <summary>
    /// The most characters of one name a read takes: 59 origins of the creation screen, the 11 of 130..140 and older rows.
    /// </summary>
    public const int MaximumHolders = 128;

    public static bool Supports(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => Supports(gateway.Inner),
        JsonGameRepository or PostgresGameRepository => true,
        _ => false,
    };

    /// <summary>The characters of <paramref name="name"/>, by id; null for a name the storage does not take.</summary>
    public static IReadOnlyList<NameHolder>? Holders(IGameRepository repository, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return repository switch
        {
            PersistenceGateway gateway => Holders(gateway.Inner, name),
            JsonGameRepository json => json.NameHolders(name),
            PostgresGameRepository postgres => postgres.NameHolders(name),
            _ => throw Unsupported(repository),
        };
    }

    /// <summary><see cref="IGameRepository.CreateCharacter"/> on the name and the origin together.</summary>
    public static Character? Create(IGameRepository repository, int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        repository switch
        {
            PersistenceGateway gateway => gateway.CreateAtOrigin(accountId, appearance, maximumCharacters),
            JsonGameRepository json => json.CreateAtOrigin(accountId, appearance, maximumCharacters),
            PostgresGameRepository postgres => postgres.CreateAtOrigin(accountId, appearance, maximumCharacters),
            _ => throw Unsupported(repository),
        };

    /// <summary>
    /// Once, before any listener and before an import: PostgreSQL's unique index follows the rule
    /// (<see cref="PostgresGameRepository.PrepareNameIndex"/>); the JSON storage has none.
    /// </summary>
    public static void Prepare(IGameRepository repository, bool retail)
    {
        if (repository is PersistenceGateway gateway)
            Prepare(gateway.Inner, retail);
        else if (repository is PostgresGameRepository postgres)
            postgres.PrepareNameIndex(retail);
    }

    private static NotSupportedException Unsupported(IGameRepository repository) =>
        new($"{repository?.GetType().Name} holds no characters by name and origin.");
}
