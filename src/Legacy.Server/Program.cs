using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Runtime;
using Legacy.Server.Battle;
using Legacy.Server.Domain;

try
{
    await RunAsync(args);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"[ERROR] {exception.Message}");
    return 1;
}

static async Task RunAsync(string[] args)
{
    var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
    if (AdminCommands.TryRun(command, args)) return;
    switch (command)
    {
        case "serve":
        {
            var options = ServerOptions.Load(args.Skip(1).ToArray());
            await using var host = new ServerHost(options);
            using var shutdown = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                shutdown.Cancel();
            };

            await host.RunAsync(shutdown.Token);
            return;
        }

        case "account-create":
        {
            if (args.Length < 2)
                throw new ArgumentException("account-create requires a username.");
            var options = ServerOptions.Load(args.Skip(2).ToArray());
            var repository = RepositoryFactory.Create(options.Storage);
            var password = Environment.GetEnvironmentVariable("LEGACY_NEW_ACCOUNT_PASSWORD");
            if (string.IsNullOrEmpty(password))
                password = ReadPassword("Password: ");
            Legacy.Server.Login.PasswordPolicy.RequireForCommand(options.Testing, args[1], password);
            var account = repository.CreateAccount(args[1], password);
            ConsoleLog.Success($"Created account '{account.Username}' with ID {account.Id}.");
            return;
        }

        default:
            Console.WriteLine("Legacy server");
            Console.WriteLine("  serve [--config p]  Start the server");
            Console.WriteLine("  account-create NAME [--config p]");
            Console.WriteLine("                      Create a local account (password prompt or");
            Console.WriteLine("                      LEGACY_NEW_ACCOUNT_PASSWORD environment variable)");
            return;
    }
}

static string ReadPassword(string prompt)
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
