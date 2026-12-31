using System.Net;
using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Runtime;
using Legacy.Server.Services;

namespace Legacy.Server.Battle.Split;

/// <summary><c>serve-battle [--config p]</c>: the Battle process.</summary>
public static class BattleHost
{
    public const string Command = "serve-battle";

    /// <summary>EX_CONFIG: the configuration is not one this process runs with; systemd does not restart it.</summary>
    public const int ConfigRefused = 78;

    /// <summary>
    /// A start that failed with an accepted configuration: the link port, the spill directory (held by another Battle process) or the
    /// public Battle port could not be taken.
    /// </summary>
    public const int StartFailed = 1;

    /// <summary>Runs the Battle process until Ctrl+C or SIGINT; returns 0 after a stop, ends the process with 78 on a refusal.</summary>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var configArgs = args.Skip(1).ToArray();
        ServerOptions options;
        try
        {
            options = ServerOptions.Load(configArgs);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or IOException or
                                              UnauthorizedAccessException or ArgumentException)
        {
            return Refuse($"the configuration cannot be read ({exception.GetType().Name}: {exception.Message})");
        }
        if (options.Testing.BattleProcess != BattleProcessTestingRule.Separate)
            return Refuse($"testing.battleProcess is {options.Testing.BattleProcess}: the battles run in the town's process " +
                "(serve); set \"battleProcess\": \"separate\" to run them here");
        var configPath = ConfigKeyCheck.ConfigPath(["serve-battle", "serve", .. configArgs]);
        IReadOnlyList<string> warnings;
        try
        {
            warnings = BattleProcessRules.Validate(options, ServerRole.Battle, configPath);
            BattleRoleOps.RefuseOffUnderNotify(options.Testing.SystemdWatchdog, Environment.GetEnvironmentVariable("NOTIFY_SOCKET"));
            BattlePveTimes.TimeLimitOf(options.Testing);
        }
        catch (InvalidDataException exception)
        {
            return Refuse(exception.Message);
        }
        var link = options.Testing.BattleProcessLink;
        BattleRoleOps.Activate(configPath, link.PublicPort, link.Port);

        // The catalogs the town loads before its rules (ServerHost), in the same order.
        var gear = ClientGearCatalog.Load(options.ClientRoot);
        var weapons = ClientWeaponCatalog.Load(options.ClientRoot);
        CityMainCommands.UseGearCatalog(gear);
        CampaignRoomProtocol.UseLayouts(CampaignMeleeLayouts.Load(options.ClientRoot));
        CampaignFlaskRing.Load(options.ClientRoot);
        var handoffs = new BattleHandoffRegistry();
        try
        {
            ServerStatics.Apply(options, ServerRole.Battle, gear, weapons, repository: null, handoffs,
                IPAddress.Parse(options.LoginPresentation.AdvertisedGameAddress));
        }
        catch (InvalidDataException exception)
        {
            return Refuse(exception.Message);
        }
        if (StaticsRefusal(options) is { } refusal)
            return Refuse(refusal);
        if (options.Testing.OnlineFile != OnlineFileTestingRule.Off) OnlinePlayers.Start(options.Testing.OnlineFile, OnlinePlayers.BattleProcess, BattleRoleOps.StatusPathFor(options.Testing.StatusFilePath, Environment.GetEnvironmentVariable("STATE_DIRECTORY")), null);
        if (options.Testing.ControlChannel != ControlChannelTestingRule.Off) GameControl.StartBattle(options.Testing.ControlChannel, options.Testing.StatusFilePath, Environment.GetEnvironmentVariable("STATE_DIRECTORY"));
        foreach (var warning in warnings)
            ConsoleLog.Warning(warning);
        byte[] key;
        try
        {
            key = LinkKey.Load(link.KeyPath, ServerRole.Battle);
        }
        catch (InvalidDataException exception)
        {
            return Refuse(exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Refuse("testing.battleProcessLink.keyPath: the link key " +
                $"{(string.IsNullOrWhiteSpace(link.KeyPath) ? LinkKey.DefaultPath : link.KeyPath)} cannot be read " +
                $"({exception.GetType().Name}: {exception.Message})");
        }
        var settings = BattleProcessRules.SettingsOf(options, ServerRole.Battle);
        var fingerprint = RuleFingerprint.Compute(options);
        var epoch = Guid.NewGuid();
        var self = new LinkPeerInfo(epoch, BattleProcess.BuildId, LinkSchema.Major, LinkSchema.Minor, LinkSchema.Hash,
            fingerprint.Hex, fingerprint.Parts, StorageIdentity: null);

        var mirror = new GameConnectionRegistry();
        var returns = new GameReturnRegistry();
        var repository = new LinkRepository();
        var service = new BattleService(new IPEndPoint(options.Battle.ToEndPoint().Address, link.PublicPort),
            new BattleProtocolProcessor(repository, handoffs, mirror, weapons, returns), mirror);
        // The matches the town places here: built from its CreateMatch, their ends handed back over the link.
        var matches = new BattleMatchLink(handoffs, mirror, weapons, repository, returns, BattleMatchTimes.Of(link));
        // The Campaign battles the town places here: built from its CreateSolo, their ends handed back over the link.
        var solos = new BattlePveLink(handoffs, mirror, weapons, repository, BattlePveTimes.Of(link),
            timeLimitSeconds: BattlePveTimes.TimeLimitOf(options.Testing));
        var battles = LinkPveRoutes.WithSolos(matches, solos);
        using var stop = new CancellationTokenSource();
        using var health = new BattleHealthProbe(link.PublicPort)
        {
            RemoteMatches = () => matches.ActiveMatches,
            MatchClocks = matches.Clocks,
            RemoteSolos = () => solos.ActiveSolos,
        };
        // The link has no stop token: it ends after the public port and its handlers (the finally below), so a result a handler gives on
        // its way out still finds the link.
        IBattleLinkServer server;
        try
        {
            server = LinkFactory.StartServer(settings, self, key, health, battles.Live, CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            return Fail($"the link cannot start on {settings.Endpoint} with the spill {settings.SpillDirectory} " +
                $"({exception.GetType().Name}: {exception.Message})");
        }
        var linkServer = (LinkServer)server;
        matches.Attach(new LinkServerMatchSends(linkServer));
        solos.Attach(new LinkServerPveSends(linkServer));
        LinkMatchRoutes.Install(linkServer, battles);
        LinkPveRoutes.Install(linkServer, solos);
        // testing.battleTell live: the tells into and out of the battles here (LinkTells.cs).
        if (BattleTell.Live) LinkTells.InstallBattle(linkServer);
        // The Battle protocol's Campaign end holds 64:02 of a battle placed here until the town's arming.
        using var held = RemotePve.Activate(solos);
        health.Start();
        // The status file's link keys, and on Windows the stop event (the same stop as Ctrl+C).
        using var attached = BattleRoleOps.Attach(server, health.DrainPath, () => { BattleRoleOps.Stopping("the stop event"); Cancel(stop); });
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            BattleRoleOps.Stopping("SIGINT");
            Cancel(stop);
        };
        ConsoleLog.Info($"Battle role: public {link.PublicPort}, link {settings.Endpoint}, persistence forced merged+queued, " +
            $"admission forced lease, fingerprint {fingerprint.Hex[..12]}, MVID {self.Mvid:D}, epoch {epoch:D}, spill " +
            $"{settings.SpillDirectory}, drain {health.DrainPath}.");
        ConsoleLog.Info(BattleProcess.RuntimeLine());
        var exit = 0;
        try
        {
            service.RunAsync(stop.Token).GetAwaiter().GetResult();
        }
        catch (System.Net.Sockets.SocketException exception) when (!stop.IsCancellationRequested)
        {
            // The public Battle port is taken or failed: the process ends with 1 after the stop below.
            exit = StartFailed;
            var line = $"serve-battle: the Battle port {link.PublicPort} failed ({exception.SocketErrorCode}: {exception.Message}); " +
                "the process ends.";
            Step("the failure line", () =>
            {
                ConsoleLog.Error(line);
                Console.Error.WriteLine("[ERROR] " + line);
            });
        }
        finally
        {
            Cancel(stop);
            Step("the link", () => server.DisposeAsync().AsTask().GetAwaiter().GetResult());
            Step("the Battle port", () => service.DisposeAsync().AsTask().GetAwaiter().GetResult());
            Step("the systemd sender and the status file", BattleRoleOps.Stop);
            Step("the last line", () =>
            {
                ConsoleLog.Info($"Battle process stopped; storage calls refused: {repository.MyCalls}.");
                QueuedConsoleSink.Drain();
            });
        }
        return exit;
    }

    internal static string? StaticsRefusal(ServerOptions options)
    {
        var mismatches = RuleFingerprint.CheckStatics(options, ServerRole.Battle);
        return mismatches.Count > 0
            ? "the rules this process runs with differ from the configuration: " + string.Join("; ", mismatches)
            : null;
    }

    /// <summary>Cancels the stop; a failing callback is one line on the standard error, never an exception out of a handler.</summary>
    private static void Cancel(CancellationTokenSource stop)
    {
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[WARN] Battle process stop: a stop callback failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>One step of the stop; a failure is one line and the next step runs.</summary>
    private static void Step(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[WARN] Battle process stop: {what} failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>
    /// A start that failed after the configuration was accepted: the systemd sender and the status file end, one error line (on the log and
    /// the standard error), the log drained.
    /// </summary>
    private static int Fail(string reason)
    {
        var line = $"serve-battle could not start: {reason.TrimEnd('.')}.";
        Step("the systemd sender and the status file", BattleRoleOps.Stop);
        try
        {
            ConsoleLog.Error(line);
            QueuedConsoleSink.Drain();
            Console.Out.Flush();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        Console.Error.WriteLine("[ERROR] " + line);
        Console.Error.Flush();
        return StartFailed;
    }

    /// <summary>One error line (on the log and the standard error), the log drained, then exit 78.</summary>
    private static int Refuse(string reason)
    {
        var line = $"serve-battle refused: {reason.TrimEnd('.')}.";
        try
        {
            ConsoleLog.Error(line);
            QueuedConsoleSink.Drain();
            Console.Out.Flush();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        Console.Error.WriteLine("[ERROR] " + line);
        Console.Error.Flush();
        Environment.Exit(ConfigRefused);
        return ConfigRefused;
    }
}
