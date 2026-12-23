using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Runtime;

/// <summary>Administration commands for the PostgreSQL store.</summary>
public static class AdminCommands
{
    public static bool TryRun(string command, string[] args)
    {
        if (ProgressionAdminCommands.TryRun(command, args))
            return true;
        switch (command)
        {
            case Battle.Split.BattleHost.Command:
            {
                var code = Battle.Split.BattleHost.Run(args);
                if (code != 0)
                    Environment.Exit(code);
                return true;
            }
            case "account-list":
            {
                using var repository = OpenPostgres(args.Skip(1).ToArray());
                var accounts = SharesNames(args.Skip(1).ToArray()) ? repository.ListAccountsWithOrigins() : repository.ListAccounts();
                foreach (var account in accounts)
                    Console.WriteLine($"{account.Id,5}  {account.Username,-32} {(account.Banned ? "BANNED " : "")}" +
                        $"created {account.CreatedAt:yyyy-MM-dd}  characters: " +
                        (account.Characters.Count == 0 ? "-" : string.Join(", ", account.Characters)));
                ConsoleLog.Success($"{accounts.Count} accounts.");
                return true;
            }
            case "account-password":
            {
                var name = RequireName(args, command);
                using var repository = OpenPostgres(args.Skip(2).ToArray());
                var password = Environment.GetEnvironmentVariable("LEGACY_NEW_ACCOUNT_PASSWORD");
                if (string.IsNullOrEmpty(password))
                    password = ReadPassword("New password: ");
                Login.PasswordPolicy.RequireForCommand(ServerOptions.Load(args.Skip(2).ToArray()).Testing, name, password);
                if (!repository.SetPassword(name, password))
                    throw new InvalidOperationException($"There is no account '{name}'.");
                ConsoleLog.Success($"The password of '{name}' is changed.");
                return true;
            }
            case "account-ban" or "account-unban":
            {
                var name = RequireName(args, command);
                using var repository = OpenPostgres(args.Skip(2).ToArray());
                var banned = command == "account-ban";
                if (!repository.SetBanned(name, banned))
                    throw new InvalidOperationException($"There is no account '{name}'.");
                ConsoleLog.Success($"'{name}' is {(banned ? "banned" : "allowed to log in again")}.");
                return true;
            }
            case "import-json":
            {
                if (args.Length < 2)
                    throw new ArgumentException("import-json requires the path of a JSON save.");
                var source = Path.GetFullPath(args[1]);
                RefuseJournaledSave(source, args.Skip(2).ToArray());
                using var repository = OpenPostgres(args.Skip(2).ToArray());
                // The unique index first, as the server's start: a save with one name on several origins goes in only under the rule.
                NameOrigins.Prepare(repository, SharesNames(args.Skip(2).ToArray()));
                foreach (var line in repository.ImportJsonState(source))
                    ConsoleLog.Info($"Imported {line}.");
                ConsoleLog.Success($"'{source}' is imported; the file itself is unchanged.");
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// <c>import-json</c> refuses a JSON save whose battle-result journal (<c>testing.persistence: journal</c>) still holds results the
    /// save has not applied.
    /// </summary>
    internal static void RefuseJournaledSave(string source, string[] configArgs)
    {
        var identityFile = source + ".identity";
        if (!File.Exists(identityFile))
            return;
        if (!Guid.TryParseExact(File.ReadAllText(identityFile).Trim(), "D", out var identity))
            throw new InvalidOperationException($"'{identityFile}' does not hold one GUID; the save's journal cannot be checked.");
        var options = ServerOptions.Load(configArgs);
        var directory = Persistence.Gateway.ResultJournal.DirectoryFor(options.Testing.PersistenceJournal);
        var waiting = Persistence.Gateway.ResultJournal.CountNotDone(directory, identity, DateTimeOffset.UtcNow, out var journal);
        if (waiting > 0)
            throw new InvalidOperationException($"'{source}' has {waiting} battle result(s) in its journal {journal} that the save " +
                "has not applied; start the server once on that save under testing.persistence journal (it applies the journal " +
                "before any listener), stop it, then import.");
    }

    /// <summary>Whether the configuration lets characters of different origins share a name (testing.sameName retail).</summary>
    private static bool SharesNames(string[] configArgs) => Login.SameName.RetailUnder(ServerOptions.Load(configArgs).Testing);

    private static PostgresGameRepository OpenPostgres(string[] configArgs)
    {
        var options = ServerOptions.Load(configArgs);
        if (!string.Equals(options.Storage.Provider, "postgres", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"This command needs storage.provider \"postgres\"; the configuration uses \"{options.Storage.Provider}\".");
        return (PostgresGameRepository)RepositoryFactory.Create(options.Storage);
    }

    private static string RequireName(string[] args, string command) =>
        args.Length >= 2 && !args[1].StartsWith("--", StringComparison.Ordinal)
            ? args[1]
            : throw new ArgumentException($"{command} requires an account name.");

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? throw new EndOfStreamException("No password was provided.");
        var characters = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return new string([.. characters]);
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (characters.Count > 0)
                    characters.RemoveAt(characters.Count - 1);
                continue;
            }
            if (!char.IsControl(key.KeyChar))
                characters.Add(key.KeyChar);
        }
    }
}
