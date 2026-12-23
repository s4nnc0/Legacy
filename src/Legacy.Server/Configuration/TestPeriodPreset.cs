using System.Reflection;
using System.Text.Json;

namespace Legacy.Server.Configuration;

public static class TestPeriodPreset
{
    /// <summary>The test period's value of each rule, in the configuration's own spelling.</summary>
    public const string RulesJson = """
        {
          "accounts": "autoCreate",
          "newCharacters": "ready",
          "weapons": "playableWithCorruption",
          "arsenal": ["*"],
          "weaponUsage": "full",
          "temper": "spread",
          "weaponDurability": "wear",
          "gearStats": "worn",
          "gearCloset": "allCapes",
          "gearResist": "table",
          "itemLoans": "base",
          "serverItems": "honor, elixir, huaTuo, sashes",
          "damage": "formula",
          "siege": "formula",
          "elementDamage": "table",
          "counterElement": "on",
          "vorpal": "half",
          "vorpalDamage": "fixed",
          "musouTaken": "power",
          "musouMinimum": "one",
          "musouRegen": "table",
          "advanceEffects": "table",
          "guardAdvances": "table",
          "baseStats": "tableNpc",
          "baseCommanders": "none",
          "supplyElement": "white",
          "supplyDrop": "test",
          "crates": "test",
          "dropTiming": "corpse",
          "officerBars": "shortAll",
          "npcBars": "proportional",
          "npcSlots": "clear",
          "npcRetire": "seen",
          "npcStreaming": "garrison",
          "npcRecovery": "plain",
          "troopSurvivors": "keep",
          "troopMeter": "tenSoldiers",
          "captureFall": "fall",
          "lieutenants": "fight",
          "lieutenantChoice": "house",
          "lieutenantGate": "confront",
          "lieutenantPlace": "master",
          "lieutenantCommands": "call",
          "lieutenantSkills": "table",
          "disconnects": "stand",
          "emptyMatch": "continue",
          "fillIns": "driven",
          "fillInCombat": "on",
          "timeOutJudgment": "judgment",
          "reviveDelay": "client",
          "battlePhrases": "server",
          "meleeRows": "cities",
          "matchClock": "resilient",
          "blacksmith": "temper",
          "returnLease": "resultsOverHouse",
          "gameLifetime": "idle",
          "marketPanels": "swallowLast"
        }
        """;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The test period's rules as options.</summary>
    public static TestingOptions Rules { get; } = JsonSerializer.Deserialize<TestingOptions>(RulesJson, Json)
        ?? throw new InvalidDataException("The test period's rules are empty.");

    /// <summary>The names of the rules the test period sets.</summary>
    public static IReadOnlyList<string> RuleNames { get; } = NamesOf(JsonDocument.Parse(RulesJson).RootElement);

    /// <summary>The configuration with the test period's rules filled in (unchanged when the switch is off).</summary>
    public static ServerOptions Apply(ServerOptions options, string configurationJson)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Testing is { TestPeriod: true } ? options with { Testing = Resolve(options.Testing, configurationJson) } : options;
    }

    /// <summary>
    /// With the switch on: every rule of <see cref="Rules"/> that the configuration's own <c>testing</c> object does not name takes the
    /// test period's value.
    /// </summary>
    public static TestingOptions Resolve(TestingOptions configured, string configurationJson)
    {
        ArgumentNullException.ThrowIfNull(configured);
        if (!configured.TestPeriod)
            return configured;
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var document = JsonDocument.Parse(configurationJson))
            foreach (var property in document.RootElement.EnumerateObject())
                if (string.Equals(property.Name, "testing", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Object)
                    named.UnionWith(NamesOf(property.Value));
        var resolved = configured with { };
        foreach (var name in RuleNames)
        {
            if (named.Contains(name))
                continue;
            var property = PropertyOf(name);
            property.SetValue(resolved, property.GetValue(Rules));
        }
        return resolved;
    }

    /// <summary>The options property a rule name sets; every name of <see cref="RulesJson"/> must have one.</summary>
    public static PropertyInfo PropertyOf(string name) =>
        typeof(TestingOptions).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
        ?? throw new InvalidDataException($"The test period names a rule the options do not have: {name}.");

    private static string[] NamesOf(JsonElement element) => element.EnumerateObject().Select(property => property.Name).ToArray();
}
