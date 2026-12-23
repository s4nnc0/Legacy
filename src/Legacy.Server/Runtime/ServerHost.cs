using Legacy.Server.Configuration;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Login;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Services;
using System.Net;
using Legacy.Server.World;
using System.Security.Cryptography;

namespace Legacy.Server.Runtime;

public sealed class ServerHost : IAsyncDisposable
{
    private readonly LauncherManifestService _launcher;
    private readonly LoginService _login;
    private readonly GameService _game;
    private readonly BattleService _battle;

    public ServerHost(ServerOptions options)
    {
        _launcher = new LauncherManifestService(options.Launcher.ToEndPoint());
        var repository = RepositoryFactory.Create(options.Storage);
        if (options.Testing.LoginIpHistory != LoginIpHistoryTestingRule.Off) LoginIpHistory.Start(options.Testing.LoginIpHistory, repository);
        if (options.Testing.ControlChannel != ControlChannelTestingRule.Off) GameControl.UseStorage(repository);
        if (options.Testing.BanEnforcement == BanEnforcementTestingRule.Sweep) Game.BanEnforcement.UseStorage(repository);
        repository = Persistence.Gateway.PersistenceGateway.Wrap(repository, options.Testing);
        var advertisedGameAddress = IPAddress.Parse(
            options.LoginPresentation.AdvertisedGameAddress);
        var launcherAddress = options.Launcher.ToEndPoint().Address;
        if (IPAddress.Any.Equals(launcherAddress))
            launcherAddress = IPAddress.Loopback;
        var presentation = new LoginPresentation(
            options.LoginPresentation.ScenarioId,
            options.LoginPresentation.WorldId,
            advertisedGameAddress,
            checked((ushort)options.Game.Port),
            options.LoginPresentation.Notice,
            $"http://{launcherAddress}:{options.Launcher.Port}{LauncherManifestService.ManifestPath}");
        CityTeleport.Advertise(presentation.AdvertisedGameAddress, presentation.GamePort);
        var tickets = new LoginTicketRegistry();
        var battleHandoffs = new BattleHandoffRegistry();
        var gameReturns = new GameReturnRegistry();
        var gameConnections = new GameConnectionRegistry();
        var wire = new LoginWireCodec(presentation);
        var processor = new LoginProtocolProcessor(repository, tickets, wire, presentation);
        _login = new LoginService(options.Login.ToEndPoint(), processor);
        var world = WorldCatalog.Load(options.SceneRoutesPath);
        var gear = ClientGearCatalog.Load(options.ClientRoot);
        var weapons = ClientWeaponCatalog.Load(options.ClientRoot);
        CityMainCommands.UseGearCatalog(gear);
        CampaignRoomProtocol.UseLayouts(CampaignMeleeLayouts.Load(options.ClientRoot));
        CampaignFlaskRing.Load(options.ClientRoot);
        ServerStatics.Apply(options, Battle.Split.ServerRole.Game, gear, weapons, repository, battleHandoffs, advertisedGameAddress);
        NameOrigins.Prepare(repository, SameName.Retail);
        if (options.Testing.OnlineFile != OnlineFileTestingRule.Off) OnlinePlayers.Start(options.Testing.OnlineFile, OnlinePlayers.TownProcess, StatusFile.PathFor(options.Testing.StatusFilePath), world);
        if (options.Testing.ControlChannel != ControlChannelTestingRule.Off) GameControl.StartTown(options.Testing.ControlChannel, options.Testing, gameConnections);
        Battle.Split.BattleProcess.UseGame(options, gameConnections, gameReturns, battleHandoffs, repository);
        var gameProcessor = new GameProtocolProcessor(
            repository,
            tickets,
            world,
            battleHandoffs,
            new BattlePresentation(
                advertisedGameAddress,
                checked((ushort)options.Battle.Port)),
            gameReturns,
            gear,
            weapons);
        _game = new GameService(
            options.Game.ToEndPoint(),
            gameProcessor,
            gameConnections);
        var battleProcessor = new BattleProtocolProcessor(
            repository,
            battleHandoffs,
            gameConnections,
            weapons,
            gameReturns,
            tutorialFlowClientSha256: options.EnableTutorialFlowPreview
                ? AcceptedClientBuilds.TutorialProfile(options) ?? GetTutorialClientHash(options.ClientRoot) : null);
        _battle = new BattleService(
            options.Battle.ToEndPoint(),
            battleProcessor,
            gameConnections,
            traceTutorialActions: options.TraceTutorialActions);
        ConsoleLog.Info(options.EnableTutorialFlowPreview
            ? "Tutorial battle mode: connected flow (opening flyover, lessons, staged encounters; no permanent completion or rewards)."
            : "Tutorial battle mode: 33 enemies (EnableTutorialFlowPreview is false).");
    }

    private static string GetTutorialClientHash(string clientRoot)
    {
        using var executable = File.OpenRead(AcceptedClientBuilds.Executable(clientRoot) ??
            throw new FileNotFoundException("The client folder holds no client the first battle's lessons run with."));
        var hash = Convert.ToHexString(SHA256.HashData(SHA256.HashData(executable)));
        if (!string.Equals(hash, BronzeSpearLessonRecognizer.VerifiedClientSha256, StringComparison.Ordinal))
            throw new InvalidDataException("scenario.json needs an accepted client in clientRoot (for the first battle's lessons). start-testperiod.bat starts without this check.");
        return hash;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(
            _launcher.RunAsync(cancellationToken),
            _login.RunAsync(cancellationToken),
            _game.RunAsync(cancellationToken),
            _battle.RunAsync(cancellationToken));
    }

    public async ValueTask DisposeAsync()
    {
        await _login.DisposeAsync();
        await _game.DisposeAsync();
        await _battle.DisposeAsync();
        await _launcher.DisposeAsync();
    }
}
