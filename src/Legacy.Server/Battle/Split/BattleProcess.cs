using System.Runtime;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>The town's side of <see cref="BattleProcessTestingRule"/>.</summary>
public static class BattleProcess
{
    public const string InProcessLine = "Battle process: inProcess (every battle runs in this process on battle.port).";

    private static CancellationTokenSource? _stop;
    private static int _clientStarts;

    /// <summary>The rule the town runs with.</summary>
    public static BattleProcessTestingRule Rule { get; private set; } = BattleProcessTestingRule.InProcess;

    /// <summary>The link to the Battle process under separate; null under inProcess.</summary>
    public static IGameLinkClient? Link { get; private set; }

    /// <summary>The town's fingerprint under separate (null under inProcess).</summary>
    public static (string Hex, IReadOnlyDictionary<string, string> Parts)? Fingerprint { get; private set; }

    /// <summary>What the town's Hello carries under separate (its process, storage identity, build, fingerprint); else null.</summary>
    internal static LinkPeerInfo? Self { get; private set; }

    /// <summary>Called once by the town's start after its rules are set.</summary>
    public static void UseGame(ServerOptions options, GameConnectionRegistry gameConnections, GameReturnRegistry gameReturns,
        BattleHandoffRegistry battleHandoffs, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Testing.BattleProcess == BattleProcessTestingRule.InProcess)
        {
            ConsoleLog.Info(InProcessLine);
            return;
        }
        ArgumentNullException.ThrowIfNull(gameConnections);
        ArgumentNullException.ThrowIfNull(gameReturns);
        ArgumentNullException.ThrowIfNull(battleHandoffs);
        ArgumentNullException.ThrowIfNull(repository);
        var warnings = BattleProcessRules.Validate(options, ServerRole.Game, TownConfigPath());
        var identity = (repository as PersistenceGateway)?.Journal?.Identity ?? throw new InvalidDataException(
            "testing.persistence: the town's storage keeps no result journal under testing.battleProcess separate (the Battle " +
            "process keeps a result on its disk under the journal's storage identity and sends it to that storage only); the " +
            $"storage is {repository.GetType().Name}.");
        foreach (var warning in warnings)
            ConsoleLog.Warning(warning);
        var link = options.Testing.BattleProcessLink;
        var settings = BattleProcessRules.SettingsOf(options, ServerRole.Game);
        var key = LinkKey.Load(link.KeyPath, ServerRole.Game);
        var fingerprint = RuleFingerprint.Compute(options);
        var self = new LinkPeerInfo(PersistenceGateway.CampaignProcess, BuildId, LinkSchema.Major, LinkSchema.Minor, LinkSchema.Hash,
            fingerprint.Hex, fingerprint.Parts, identity);
        var stop = new CancellationTokenSource();
        var client = LinkFactory.StartClient(settings, self, key, stop.Token);
        Interlocked.Increment(ref _clientStarts);
        try
        {
            GameSplit.Install((LinkClient)client, link, gameConnections, gameReturns, repository);
            PveSplit.Install((LinkClient)client, options, gameConnections, gameReturns, battleHandoffs, repository);
        }
        catch
        {
            PveSplit.Reset();
            GameSplit.Reset();
            stop.Cancel();
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
        _stop = stop;
        Link = client;
        Fingerprint = fingerprint;
        Self = self;
        Rule = BattleProcessTestingRule.Separate;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
        ConsoleLog.Info($"Battle process: separate (public {link.PublicPort}, link {settings.Endpoint}, contract {LinkSchema.Major}." +
            $"{LinkSchema.Minor}, fingerprint {fingerprint.Hex[..12]}, MVID {BuildId:D}, Campaign " +
            $"{(PveSplit.Current is null ? "inProcess" : "separate")}; storage identity " +
            $"{identity:D}).");
        ConsoleLog.Info(RuntimeLine());
    }

    /// <summary>The build both processes compare (a different one with the same contract is a warning, not a refusal).</summary>
    public static Guid BuildId => typeof(ArenaMatch).Assembly.ManifestModule.ModuleVersionId;

    internal static string? TownConfigPath() => ConfigKeyCheck.ConfigPath(Environment.GetCommandLineArgs());

    /// <summary>The runtime's GC mode, thread-pool minimum and processor count, one start line for each process.</summary>
    public static string RuntimeLine()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        return $"Runtime: GC {(GCSettings.IsServerGC ? "server" : "workstation")}" +
            $"{(GCSettings.LatencyMode == GCLatencyMode.Batch ? "" : ", concurrent")}, thread pool minimum {workers}/{io}, " +
            $"{Environment.ProcessorCount} processors.";
    }

    /// <summary>Stops the link client (the process's end).</summary>
    internal static void Stop()
    {
        var stop = Interlocked.Exchange(ref _stop, null);
        if (stop is null)
            return;
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[WARN] Battle process: the link client's stop failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>Stops the link client and returns the town's side to inProcess, as before <see cref="UseGame"/>.</summary>
    internal static void Reset()
    {
        var link = Link;
        PveSplit.Reset();
        GameSplit.Reset();
        Stop();
        try
        {
            link?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[WARN] Battle process: the link client's end failed ({exception.GetType().Name}: {exception.Message}).");
        }
        Link = null;
        Fingerprint = null;
        Self = null;
        Rule = BattleProcessTestingRule.InProcess;
    }
}
