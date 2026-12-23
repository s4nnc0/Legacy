using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Configuration;

/// <summary>What the start says of a configuration key the server does not read (<see cref="ConfigKeyCheck"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConfigCheckTestingRule>))]
public enum ConfigCheckTestingRule
{
    /// <summary>Nothing is read again; an unknown key is skipped with no line.</summary>
    Silent,

    Warn,
}

/// <summary><see cref="ConfigCheckTestingRule.Warn"/>: the keys of a configuration the server does not read.</summary>
public static class ConfigKeyCheck
{
    /// <summary>The unknown keys named in the line; the rest are counted.</summary>
    public const int Listed = 32;

    /// <summary>The rule the server runs with (testing.configCheck).</summary>
    public static ConfigCheckTestingRule Rule { get; private set; } = ConfigCheckTestingRule.Silent;

    public static void Use(ConfigCheckTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.configCheck must be silent or warn; the configuration gives {rule:D}.");
        Rule = rule;
        if (rule == ConfigCheckTestingRule.Silent)
            return;
        var path = ConfigPath(Environment.GetCommandLineArgs());
        if (path is null)
        {
            ConsoleLog.Warning("Configuration check: this process's command line names no serve configuration; nothing is checked.");
            return;
        }
        IReadOnlyList<string> unknown;
        int keys;
        try
        {
            unknown = UnknownKeys(File.ReadAllText(path), out keys);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            ConsoleLog.Warning($"Configuration check: {path} could not be read again ({exception.GetType().Name}: {exception.Message}).");
            return;
        }
        if (unknown.Count == 0)
            ConsoleLog.Info(Describe(path, unknown, keys));
        else
            ConsoleLog.Warning(Describe(path, unknown, keys));
    }

    public static string Describe(string path, IReadOnlyList<string> unknown, int keys)
    {
        ArgumentNullException.ThrowIfNull(unknown);
        if (unknown.Count == 0)
            return $"Configuration check: every one of the {keys} keys of {path} names a setting.";
        var named = string.Join(", ", unknown.Take(Listed));
        var rest = unknown.Count > Listed ? $" and {unknown.Count - Listed} more" : "";
        return $"Configuration check: {unknown.Count} key{(unknown.Count == 1 ? "" : "s")} of {path} name{(unknown.Count == 1 ? "s" : "")} " +
            $"no setting and {(unknown.Count == 1 ? "is" : "are")} ignored: {named}{rest} (a rule left out keeps its default, or under " +
            "testPeriod the test period's value).";
    }

    public static IReadOnlyList<string> UnknownKeys(string json, out int keys)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var unknown = new List<string>();
        keys = 0;
        Walk(document.RootElement, typeof(ServerOptions), "", unknown, ref keys);
        return unknown;
    }

    /// <summary>
    /// The configuration <c>serve</c> reads for <paramref name="commandLine"/> (<see cref="Environment.GetCommandLineArgs"/>, the program
    /// first).
    /// </summary>
    public static string? ConfigPath(string[] commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var at = Array.FindIndex(commandLine, 0, Math.Min(commandLine.Length, 2),
            item => string.Equals(item, "serve", StringComparison.OrdinalIgnoreCase));
        if (at < 0)
            return null;
        for (var index = at + 1; index < commandLine.Length; index++)
            if (string.Equals(commandLine[index], "--config", StringComparison.OrdinalIgnoreCase))
                return index + 1 < commandLine.Length ? Path.GetFullPath(commandLine[index + 1]) : null;
        foreach (var directory in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var candidate = Path.Combine(directory, "server.json");
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static void Walk(JsonElement element, Type type, string prefix, List<string> unknown, ref int keys)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return;
        var known = Settings(type);
        foreach (var property in element.EnumerateObject())
        {
            keys++;
            var name = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            if (!known.TryGetValue(property.Name, out var setting))
            {
                unknown.Add(name);
                continue;
            }
            if (IsSettingsObject(setting))
                Walk(property.Value, setting, name, unknown, ref keys);
        }
    }

    private static Dictionary<string, Type> Settings(Type type)
    {
        var settings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length > 0 ||
                property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
                continue;
            settings[property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name] = property.PropertyType;
        }
        return settings;
    }

    private static bool IsSettingsObject(Type type) =>
        type.IsClass && type != typeof(string) && !typeof(IEnumerable).IsAssignableFrom(type);
}
