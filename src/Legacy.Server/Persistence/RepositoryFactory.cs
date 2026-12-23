using Legacy.Server.Configuration;

namespace Legacy.Server.Persistence;

public static class RepositoryFactory
{
    public static IGameRepository Create(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Provider.ToLowerInvariant() switch
        {
            "json" => new JsonGameRepository(options.Path),
            "postgres" => Postgres.PostgresGameRepository.Open(options.Path),
            _ => throw new InvalidDataException(
                $"Storage provider '{options.Provider}' is not implemented.")
        };
    }
}
