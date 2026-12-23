using System.Globalization;
using System.Net.NetworkInformation;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Runtime;

/// <summary>The administration command of <see cref="ProgressionTestingRule.Retail"/>.</summary>
public static class ProgressionAdminCommands
{
    public const string GrantCommand = "points-grant";

    /// <summary>Runs <c>points-grant</c> when <paramref name="command"/> is it (one result line); false for every other command.</summary>
    public static bool TryRun(string command, string[] args)
    {
        if (!string.Equals(command, GrantCommand, StringComparison.Ordinal))
            return false;
        var grant = Grant(args);
        ConsoleLog.Success($"Character '{grant.Character}' (ID {grant.CharacterId}): Legacy Points {grant.Before} + {grant.Granted} = " +
            $"{grant.After} (at most {RetailSheet.LegacyPointsCeiling}).");
        return true;
    }

    /// <summary><c>points-grant</c> with <paramref name="args"/> (the command first): what it gave.</summary>
    internal static LegacyPointsGrant Grant(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length < 3 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal) ||
            args[2].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{GrantCommand} requires a character name and an amount: {GrantCommand} CHARACTER AMOUNT [--config p].");
        var name = args[1];
        if (!long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount < 1 ||
            amount > RetailSheet.LegacyPointsCeiling)
            throw new ArgumentException($"{GrantCommand}: the amount is 1..{RetailSheet.LegacyPointsCeiling} Legacy Points (\"{args[2]}\").");
        var configuration = args.Skip(3).ToArray();
        var options = ServerOptions.Load(configuration);
        if (options.Testing.Progression != ProgressionTestingRule.Retail)
            throw new InvalidOperationException($"{GrantCommand} is a command of testing.progression retail; the configuration gives " +
                $"{options.Testing.Progression}.");
        ProgressionRules.Validate(options, ProgressionRules.ConfigurationText(ServerRole.Game, ["serve", .. configuration]));
        var listening = ListeningPorts(options);
        if (listening.Count > 0)
            throw new InvalidOperationException($"{GrantCommand}: port {string.Join(", ", listening)} of the configuration listens; the " +
                "server on the JSON storage holds the state in memory and its next save would write over the grant: stop it, run " +
                $"{GrantCommand}, start it again.");
        var storage = new JsonGameRepository(options.Storage.Path);
        var rule = ProgressionRules.Rule;
        ProgressionRules.Use(ProgressionTestingRule.Retail);
        try
        {
            return storage.GrantLegacyPoints(name, amount, RetailSheet.LegacyPointsCeiling, NamedCharacter(options, storage, name))
                ?? throw new InvalidOperationException($"{GrantCommand}: no character '{name}' in {options.Storage.Path}.");
        }
        finally
        {
            ProgressionRules.Use(rule);
        }
    }

    /// <summary>
    /// Under testing.sameName retail the id of the character <paramref name="name"/> names, "name.suffix" for one of several of one name.
    /// </summary>
    private static int NamedCharacter(ServerOptions options, JsonGameRepository storage, string name)
    {
        if (!Login.SameName.RetailUnder(options.Testing))
            return 0;
        var found = Game.NameOrigin.Resolve(storage.NameHolders, name, 0, mayBeCut: false, out var several);
        if (several.Count > 0)
            throw new InvalidOperationException($"{GrantCommand}: {several.Count} characters are named '{name}'; give one of " +
                $"{string.Join(", ", Game.NameOrigin.Listed(several))}.");
        // Not found under retail is a refusal: the name alone would take a stored name that reads "name.suffix" for that character.
        return found?.CharacterId ?? throw new InvalidOperationException($"{GrantCommand}: no character '{name}' in {options.Storage.Path}.");
    }

    /// <summary>
    /// The launcher, login, game and battle ports of <paramref name="options"/> that a TCP listener of this machine holds.
    /// </summary>
    internal static IReadOnlyList<int> ListeningPorts(ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int[] ports = [options.Launcher.Port, options.Login.Port, options.Game.Port, options.Battle.Port];
        return [.. IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port)
            .Where(port => ports.Contains(port)).Distinct().Order()];
    }
}
