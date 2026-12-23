using System.Collections;
using System.Reflection;
using System.Text.Json;
using Legacy.Server.Battle.Split;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Configuration;

/// <summary>The process-wide progression rule (<see cref="ProgressionTestingRule"/>, <c>testing.progression</c>).</summary>
public static class ProgressionRules
{
    /// <summary>The scenario the retail progression runs with: 9, Battle of Yi Ling, whose rulers greet a new character.</summary>
    public const byte Scenario = 9;

    /// <summary>
    /// The <c>testing</c> rules that give or unlock more than a new character's retail sheet, as the configuration writes them.
    /// </summary>
    public static IReadOnlyList<string> DecidedRules { get; } =
    [
        "newCharacters", "testWallet", "ores", "characterStatus", "characterInfo", "itemStacks", "armorySlots", "houseLayout",
        "weapons", "arsenal", "arsenalTemper", "arsenalRank", "weaponUsage", "temper", "temperFill", "weaponShop",
        "blacksmith", "blacksmithCost", "specialChance", "emblemPoints", "modifyValues", "grinding", "forge", "forgeFurniture",
        "loom", "loomFurniture", "loomScrolls", "loomDyes", "loomSew", "gearCloset", "gearSlots",
        "itemLoans", "serverItems",
        "lieutenants", "lieutenantChoice", "lieutenantGate", "lieutenantPlace", "lieutenantCommands",
    ];

    private static readonly TestingOptions Defaults = new();

    /// <summary>The rule of the process (set once at the start).</summary>
    public static ProgressionTestingRule Rule { get; private set; } = ProgressionTestingRule.Off;

    /// <summary>
    /// The World Selection scenario of the process under retail (<c>loginPresentation.scenarioId</c>, set by <see cref="Apply"/>).
    /// </summary>
    public static byte ScenarioId { get; private set; }

    /// <summary>Sets the scenario of the process (<see cref="Apply"/>).</summary>
    public static void UseScenario(byte scenarioId) => ScenarioId = scenarioId;

    /// <summary>Whether the progression runs: the hooks of the progression ask this and nothing else.</summary>
    public static bool Retail => Rule == ProgressionTestingRule.Retail;

    /// <summary>Sets the rule of the process.</summary>
    public static void Use(ProgressionTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.progression must be off or retail; the configuration gives {rule:D}.");
        Rule = rule;
    }

    public static void Apply(ServerOptions options, ServerRole role)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Testing.Progression == ProgressionTestingRule.Off)
        {
            Use(ProgressionTestingRule.Off);
            return;
        }
        Validate(options, ConfigurationText(role, Environment.GetCommandLineArgs()));
        Use(options.Testing.Progression);
        UseScenario(options.LoginPresentation.ScenarioId);
        ConsoleLog.Info(StartLine(options));
        // testing.progression retail: the Arena's drop rules the configuration names do not rule the PvE drops
        // (Battle/Scenario/RetailItemDrops.cs).
        if (Battle.Scenario.RetailItemDrops.ArenaRulesLine(NamedTestingKeys(ConfigurationText(role, Environment.GetCommandLineArgs()))) is { } arenaDrops) ConsoleLog.Warning(arenaDrops);
    }

    public static void Validate(ServerOptions options, string? configurationJson)
    {
        ArgumentNullException.ThrowIfNull(options);
        var testing = options.Testing ?? throw new InvalidDataException("testing is missing.");
        if (!Enum.IsDefined(testing.Progression))
            throw new InvalidDataException($"testing.progression must be off or retail; the configuration gives {testing.Progression:D}.");
        if (testing.Progression == ProgressionTestingRule.Off)
            return;
        if (testing.TestPeriod)
            throw new InvalidDataException("testing.progression retail does not run with testing.testPeriod true: the test period gives " +
                "the rules the progression decides their test period's values (newCharacters ready, testWallet full, weapons, arsenal, " +
                "lieutenants, ...); leave testPeriod out.");
        var named = NamedTestingKeys(configurationJson);
        foreach (var name in DecidedRules)
        {
            var property = PropertyOf(name);
            var value = property.GetValue(testing);
            if (named.Contains(name) || !SameValue(value, property.GetValue(Defaults)))
                throw new InvalidDataException($"testing.progression retail does not run with testing.{name} in the configuration " +
                    $"(it gives {Describe(value)}): under retail the progression decides what it gives; leave it out.");
        }
        if (!options.EnableTutorialFlowPreview)
            throw new InvalidDataException("testing.progression retail needs enableTutorialFlowPreview true: a new character's way " +
                "starts with the connected First Battle flow.");
        if (!string.Equals(options.Storage.Provider, "json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("testing.progression retail needs storage.provider json: only the JSON storage keeps the " +
                $"progress records; the configuration gives \"{options.Storage.Provider}\".");
        if (options.LoginPresentation.ScenarioId != Scenario && options.LoginPresentation.ScenarioId != Game.Scenario.ScenarioTen.ScenarioId)
            throw new InvalidDataException($"testing.progression retail needs loginPresentation.scenarioId {Scenario} or " +
                $"{Game.Scenario.ScenarioTen.ScenarioId}: a new character's way is the one of its rulers; the configuration gives " +
                $"{options.LoginPresentation.ScenarioId}.");
    }

    /// <summary>The start line under retail.</summary>
    public static string StartLine(ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return $"Progression: {options.Testing.Progression} (a new character gets its progress record at creation: Honor 0, " +
            "Status 0 (Recruit), no Officer, Fame 0, the five domestic skills at 0; the configuration names none of the " +
            $"{DecidedRules.Count} rules the progression decides; storage {options.Storage.Provider}, scenario " +
            $"{options.LoginPresentation.ScenarioId})." + (options.LoginPresentation.ScenarioId == Game.Scenario.ScenarioTen.ScenarioId
                ? " " + Game.Scenario.ScenarioTen.StartLine() : "");
    }

    internal static string? ConfigurationText(ServerRole role, string[] commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var line = commandLine;
        if (role == ServerRole.Battle)
            line = [.. line.Select(item => string.Equals(item, "serve-battle", StringComparison.OrdinalIgnoreCase) ? "serve" : item)];
        var path = ConfigKeyCheck.ConfigPath(line);
        if (path is null)
            return null;
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"testing.progression: {path} could not be read again for its keys " +
                $"({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>
    /// The keys of the <c>testing</c> object of <paramref name="configurationJson"/>, without regard to case; none without a text.
    /// </summary>
    internal static IReadOnlySet<string> NamedTestingKeys(string? configurationJson)
    {
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(configurationJson))
            return named;
        try
        {
            using var document = JsonDocument.Parse(configurationJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return named;
            foreach (var property in document.RootElement.EnumerateObject())
                if (string.Equals(property.Name, "testing", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Object)
                    foreach (var key in property.Value.EnumerateObject())
                        named.Add(key.Name);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"testing.progression: the configuration could not be read again for its keys ({exception.Message}).");
        }
        return named;
    }

    /// <summary>The options property of a rule name.</summary>
    internal static PropertyInfo PropertyOf(string name) =>
        typeof(TestingOptions).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
        ?? throw new InvalidOperationException($"testing.progression: the options have no rule {name}.");

    private static bool SameValue(object? value, object? standard) =>
        value is IEnumerable values and not string && standard is IEnumerable standards and not string
            ? values.Cast<object?>().SequenceEqual(standards.Cast<object?>())
            : Equals(value, standard);

    private static string Describe(object? value) =>
        value is IEnumerable values and not string ? "[" + string.Join(", ", values.Cast<object?>()) + "]" : value?.ToString() ?? "null";
}
