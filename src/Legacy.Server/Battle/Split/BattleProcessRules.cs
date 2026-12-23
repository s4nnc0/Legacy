using System.Net;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle.Split;

public static class BattleProcessRules
{
    /// <summary>The Results lease of a finished battle (Game login within it), in seconds.</summary>
    public const int ResultsLeaseSeconds = 75;

    /// <summary>The longest resend wait of an unacknowledged link message.</summary>
    public const int ResendMaxMs = 30_000;

    /// <summary>The link outbox's byte limit.</summary>
    public const long OutboxBytes = 16L * 1024 * 1024;

    /// <summary>Spilled results on disk, at most; above it the Battle process takes no new match.</summary>
    public const int SpillLimit = 10_000;

    /// <summary>The spill directory's byte limit.</summary>
    public const long SpillBytes = 64L * 1024 * 1024;

    /// <summary>The live battles one Battle process may hold, at most (maxRemoteMatches + maxRemoteSolos).</summary>
    public const int MaxLiveBattles = 7000;

    /// <summary>The persistence the town needs under separate: a result the Battle process sends is applied once, journaled.</summary>
    public const PersistenceTestingRule GamePersistence =
        PersistenceTestingRule.Merged | PersistenceTestingRule.Queued | PersistenceTestingRule.Journal;

    /// <summary>The persistence the Battle process runs with whatever the configuration says (it has no storage).</summary>
    public const PersistenceTestingRule BattlePersistence = PersistenceTestingRule.Merged | PersistenceTestingRule.Queued;

    public static IReadOnlyList<string> Validate(ServerOptions options, ServerRole role, string? configPath = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var testing = options.Testing ?? throw new InvalidDataException("testing is missing.");
        if (!Enum.IsDefined(testing.BattleProcess))
            throw new InvalidDataException($"testing.battleProcess must be inProcess or separate; the configuration gives {testing.BattleProcess:D}.");
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role));
        if (testing.BattleProcess == BattleProcessTestingRule.InProcess)
            return [];
        var link = testing.BattleProcessLink ?? throw new InvalidDataException(
            "testing.battleProcessLink is null; leave it out for the defaults.");
        if (UnknownLinkKeys(configPath) is [var unknown, ..])
            throw new InvalidDataException($"{unknown} names no setting of testing.battleProcessLink (a misspelt key would run as its " +
                $"default); its keys are {string.Join(", ", LinkKeyNames())}.");
        if (role == ServerRole.Game && (testing.Persistence & GamePersistence) != GamePersistence)
            throw new InvalidDataException($"testing.persistence must hold merged, queued and journal under testing.battleProcess " +
                $"separate (the town applies each result the Battle process sends once, journaled); the configuration gives {testing.Persistence}.");
        if (testing.LogSink != LogSinkTestingRule.Queued)
            throw new InvalidDataException($"testing.logSink must be queued under testing.battleProcess separate; the configuration gives {testing.LogSink}.");
        if (testing.GameAdmission != GameAdmissionTestingRule.Lease)
            throw new InvalidDataException("testing.gameAdmission must be lease under testing.battleProcess separate (a Results login " +
                $"from the Battle process reads no storage); the configuration gives {testing.GameAdmission}.");
        if (testing.BattleOutbox != BattleOutboxTestingRule.Bounded)
            throw new InvalidDataException("testing.battleOutbox must be bounded under testing.battleProcess separate (the Battle " +
                $"process's memory has a limit); the configuration gives {testing.BattleOutbox}.");
        if (!IPAddress.TryParse(link.Address, out var address) || !IPAddress.IsLoopback(address))
            throw new InvalidDataException($"testing.battleProcessLink.address must be a loopback address; the configuration gives \"{link.Address}\".");
        Range(link.Port, IPEndPoint.MinPort + 1, IPEndPoint.MaxPort, "port");
        Range(link.PublicPort, IPEndPoint.MinPort + 1, IPEndPoint.MaxPort, "publicPort");
        var services = new (string Name, int Port)[]
        {
            ("launcher.port", options.Launcher.Port), ("login.port", options.Login.Port),
            ("game.port", options.Game.Port), ("battle.port", options.Battle.Port),
        };
        foreach (var (name, port) in services)
        {
            if (link.Port == port)
                throw new InvalidDataException($"testing.battleProcessLink.port {link.Port} is also {name}; every port must be its own.");
            if (link.PublicPort == port)
                throw new InvalidDataException($"testing.battleProcessLink.publicPort {link.PublicPort} is also {name}; every port must be its own.");
        }
        if (link.Port == link.PublicPort)
            throw new InvalidDataException($"testing.battleProcessLink.port and publicPort are both {link.Port}; every port must be its own.");
        if (!string.IsNullOrWhiteSpace(link.KeyPath) && !Path.IsPathFullyQualified(link.KeyPath))
            throw new InvalidDataException($"testing.battleProcessLink.keyPath must be a full path (both processes read it, each from " +
                $"its own working directory); the configuration gives \"{link.KeyPath}\".");
        if (!OperatingSystem.IsWindows())
        {
            var key = string.IsNullOrWhiteSpace(link.KeyPath) ? LinkKey.DefaultPath : link.KeyPath;
            if (!File.Exists(key))
                throw new InvalidDataException($"testing.battleProcessLink.keyPath: the link key {key} does not exist; write it with " +
                    "'openssl rand -hex 32' (mode 0640, owner root, group legacy).");
        }
        Range(link.MaxRemoteMatches, 0, 4096, "maxRemoteMatches");
        Range(link.MaxRemoteSolos, 0, 4096, "maxRemoteSolos");
        if (link.MaxRemoteMatches + link.MaxRemoteSolos > MaxLiveBattles)
            throw new InvalidDataException($"testing.battleProcessLink.maxRemoteMatches + maxRemoteSolos must be at most {MaxLiveBattles} " +
                $"(the Welcome lists every live battle in one frame of at most {LinkFrames.WelcomeLimit} B); the configuration gives " +
                $"{link.MaxRemoteMatches} + {link.MaxRemoteSolos}.");
        Range(link.CreateTimeoutMs, 100, 60_000, "createTimeoutMs");
        Range(link.SettleCapSeconds, 1, 3600, "settleCapSeconds");
        Range(link.DurableCapSeconds, 1, 3600, "durableCapSeconds");
        Range(link.RetireCapSeconds, 1, 3600, "retireCapSeconds");
        Range(link.ReturnCapSeconds, ResultsLeaseSeconds + 1, 3600, "returnCapSeconds");
        if (link.SeatLingerSeconds < link.SettleCapSeconds + link.ReturnCapSeconds + 10)
            throw new InvalidDataException($"testing.battleProcessLink.seatLingerSeconds must be at least settleCapSeconds + returnCapSeconds " +
                $"+ 10 ({link.SettleCapSeconds + link.ReturnCapSeconds + 10}); the configuration gives {link.SeatLingerSeconds}.");
        Range(link.SeatLingerSeconds, 1, 7200, "seatLingerSeconds");
        Range(link.ResendMs, 100, ResendMaxMs, "resendMs");
        Range(link.StatusMaxAgeMs, 100, 60_000, "statusMaxAgeMs");
        Range(link.TickLagLimitMs, 1, 10_000, "tickLagLimitMs");
        Range(link.OutboxLimit, 1, 65_536, "outboxLimit");
        Range(link.SpillMaxAgeDays, 1, (int)Persistence.Gateway.ResultJournal.MaximumAge.TotalDays, "spillMaxAgeDays");
        if (!Enum.IsDefined(link.Fallback))
            throw new InvalidDataException($"testing.battleProcessLink.fallback must be inProcess; the configuration gives {link.Fallback:D}.");
        if (!string.IsNullOrWhiteSpace(link.SpillPath) && !Path.IsPathFullyQualified(link.SpillPath))
            throw new InvalidDataException($"testing.battleProcessLink.spillPath must be a full path; the configuration gives \"{link.SpillPath}\".");
        var spill = SpillDirectoryOf(link.SpillPath, Environment.GetEnvironmentVariable("STATE_DIRECTORY"), link.PublicPort);
        if (!Path.IsPathFullyQualified(spill))
            throw new InvalidDataException($"testing.battleProcessLink.spillPath: without it the spill would be \"{spill}\", relative to " +
                "the working directory (no $STATE_DIRECTORY and no home directory); set a full path.");
        var warnings = new List<string>(1);
        var limits = ConnectionLimitsOf(testing);
        if (limits is null)
            warnings.Add($"Battle process: this build has no connection limits (testing.connectionLimits): the public Battle port " +
                $"{link.PublicPort} takes connections without a limit per address.");
        else if (!limits.Value.Set)
            warnings.Add($"Battle process: testing.{limits.Value.Name} is {limits.Value.Value}: the public Battle port {link.PublicPort} " +
                "takes connections without a limit per address.");
        return warnings;
    }

    public static LinkSettings SettingsOf(ServerOptions options, ServerRole role)
    {
        ArgumentNullException.ThrowIfNull(options);
        var link = options.Testing.BattleProcessLink;
        return new LinkSettings(
            new IPEndPoint(IPAddress.Parse(link.Address), link.Port),
            link.ResendMs,
            ResendMaxMs,
            link.StatusMaxAgeMs,
            link.CreateTimeoutMs,
            link.OutboxLimit,
            OutboxBytes,
            SpillDirectoryOf(link.SpillPath, Environment.GetEnvironmentVariable("STATE_DIRECTORY"), link.PublicPort),
            TimeSpan.FromDays(link.SpillMaxAgeDays),
            SpillLimit,
            SpillBytes,
            link.MaxRemoteMatches,
            link.MaxRemoteSolos);
    }

    /// <summary>
    /// The spill directory: the configured path; else <c>battle-outbox</c> in the first directory of <c>$STATE_DIRECTORY</c> on Linux.
    /// </summary>
    internal static string SpillDirectoryOf(string? configured, string? stateDirectory, int publicPort, string? localData = null)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured);
        if (!OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(stateDirectory))
            return Path.Combine(Path.GetFullPath(stateDirectory.Split(':')[0]), "battle-outbox");
        return Path.Combine(localData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Legacy",
            $"battle-{publicPort}", "outbox");
    }

    internal static IReadOnlyList<string> UnknownLinkKeys(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
            return [];
        IReadOnlyList<string> unknown;
        try
        {
            unknown = ConfigKeyCheck.UnknownKeys(File.ReadAllText(configPath), out _);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException($"testing.battleProcessLink: {configPath} could not be read again for its keys " +
                $"({exception.GetType().Name}: {exception.Message}).");
        }
        return [.. unknown.Where(key => key.StartsWith(LinkPrefix, StringComparison.OrdinalIgnoreCase))];
    }

    private const string LinkPrefix = "testing.battleProcessLink.";

    /// <summary>The keys of <c>testing.battleProcessLink</c>, as the configuration writes them.</summary>
    internal static IEnumerable<string> LinkKeyNames() =>
        typeof(BattleProcessLinkOptions).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(property => property.SetMethod is { IsPublic: true })
            .Select(property => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property.Name));

    /// <summary>
    /// The per-address connection limit rule of the build, read by name (<c>testing.connectionLimits</c>, its first value meaning no
    /// limit); null when the build has none.
    /// </summary>
    internal static (string Name, string Value, bool Set)? ConnectionLimitsOf(TestingOptions testing)
    {
        var property = typeof(TestingOptions).GetProperty("ConnectionLimits");
        if (property?.GetValue(testing) is not Enum value)
            return null;
        var unset = Enum.GetValues(value.GetType()).Cast<Enum>().FirstOrDefault();
        return ("connectionLimits", value.ToString(), unset is null || !value.Equals(unset));
    }

    private static void Range(int value, int minimum, int maximum, string name)
    {
        if (value < minimum || value > maximum)
            throw new InvalidDataException($"testing.battleProcessLink.{name} must be {minimum}..{maximum}; the configuration gives {value}.");
    }
}
