using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>Where the PostgreSQL connection string comes from.</summary>
public static class PostgresConnectionSource
{
    public const string EnvironmentVariable = "LEGACY_POSTGRES";

    public static string Resolve(string path)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"The PostgreSQL connection file '{path}' does not exist (or set {EnvironmentVariable}).", path);
        return Parse(File.ReadAllLines(path))
            ?? throw new InvalidDataException($"The PostgreSQL connection file '{path}' holds no connection string.");
    }

    public static string? Parse(IEnumerable<string> lines)
    {
        string? single = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("CONNECTION=", StringComparison.OrdinalIgnoreCase))
                return line["CONNECTION=".Length..].Trim();
            if (single is null && NamesAHost(line))
                single = line;
        }
        return single;
    }

    /// <summary>The database a connection string opens and where it came from, without the password, for the log.</summary>
    public static string Describe(string path, string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        var source = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable))
            ? $"'{path}'"
            : $"{EnvironmentVariable} (the file '{path}' is not read)";
        var schema = string.IsNullOrEmpty(target.SearchPath) ? "" : $", schema {target.SearchPath}";
        return $"PostgreSQL {target.Host}:{target.Port}/{target.Database} as {target.Username}{schema}, from {source}";
    }

    // A line of another kind (POSTGRES_USER=..., PGHOST=...) has an unknown keyword: the builder refuses it.
    private static bool NamesAHost(string line)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(new NpgsqlConnectionStringBuilder(line).Host);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
