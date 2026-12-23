using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The rules that change a battle, as one SHA-256 and its parts, so the town places a match in the Battle process only when both run the
/// same rules (LinkMode.Place).
/// </summary>
public static class RuleFingerprint
{
    /// <summary>The <c>testing</c> keys that differ by process on purpose and stay out of the fingerprint.</summary>
    public static IReadOnlyList<string> LocalTestingKeys { get; } = ["persistence", "persistenceJournal", "battleAdmission", "battleProcessLink"];

    /// <summary>Every client file the start reads below <c>clientRoot</c>, by the loader that reads it.</summary>
    public static IReadOnlyList<string> ClientFiles { get; } =
    [
        "LoadData/4003/0002.bin",
        "LoadData/0003/0000.bin",
        "LoadData/4003/0000.bin",
        "LoadData/0002/0100.bin",
        "LoadData/0002/00000004.bin",
        "LoadData/4002/0200.bin",
        "LoadData/4002/00000002.bin",
        "LoadData/0006/ct000000.bin",
        "LoadData/0002/00000005.bin",
        "LoadData/0002/00000007.bin",
        "LoadData/0002/0300.bin",
        "LoadData/0009/00000001.bin",
        "LoadData/0002/0400.bin",
    ];

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The fingerprint of <paramref name="options"/> (lowercase hex) and its parts by name.</summary>
    public static (string Hex, IReadOnlyDictionary<string, string> Parts) Compute(ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var parts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using (var testing = JsonSerializer.SerializeToDocument(options.Testing, Json))
            foreach (var property in testing.RootElement.EnumerateObject())
                if (!LocalTestingKeys.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    parts["testing." + property.Name] = property.Value.GetRawText();
        using (var authority = JsonSerializer.SerializeToDocument(options.NpcAuthority, Json))
            foreach (var property in authority.RootElement.EnumerateObject())
                parts["npcAuthority." + property.Name] = property.Value.GetRawText();
        parts["enableTutorialFlowPreview"] = options.EnableTutorialFlowPreview ? "true" : "false";
        parts["traceTutorialActions"] = options.TraceTutorialActions ? "true" : "false";
        parts["knobs"] = string.Join(",", BattleKnobs.Battle.Order(StringComparer.Ordinal));
        foreach (var (name, value) in BattleKnobs.BattleValues())
            parts["knob." + name] = value;
        foreach (var file in ClientFiles)
            parts["client." + file] = HashOf(Path.Combine(options.ClientRoot, file));
        // The NPC stat rows, only under testing.campaignDamage retail: both processes need the same ones for the hits of a Campaign battle.
        if (options.Testing.CampaignDamage == CampaignDamageTestingRule.Retail) parts["client.LoadData/0002/09000004.bin"] = HashOf(Path.Combine(options.ClientRoot, "LoadData/0002/09000004.bin"));
        return (HexOf(parts), parts);
    }

    /// <summary>The SHA-256 (lowercase hex) of the parts, one "name=value" line each, in ordinal order of the names.</summary>
    public static string HexOf(IReadOnlyDictionary<string, string> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var text = new StringBuilder();
        foreach (var (name, value) in parts.OrderBy(part => part.Key, StringComparer.Ordinal))
            text.Append(name).Append('=').Append(value).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    public static IReadOnlyList<string> CheckStatics(ServerOptions options, ServerRole role)
    {
        ArgumentNullException.ThrowIfNull(options);
        var effective = Runtime.ServerStatics.Effective(options, role).Testing;
        var rules = typeof(TestingOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType.IsEnum)
            .GroupBy(property => property.PropertyType)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var replaced = role == ServerRole.Battle
            ? new[] { typeof(Runtime.SystemdNotify), typeof(Runtime.StatusFile), typeof(ConfigKeyCheck), typeof(BattleProcess) }
            : [typeof(BattleRoleOps), typeof(BattleProcess)];
        var problems = new List<string>();
        foreach (var (owner, property) in RuleProperties())
        {
            if (replaced.Contains(owner))
                continue;
            if (property.PropertyType == typeof(NpcAuthorityOptions))
            {
                if (!Equals(property.GetValue(null), options.NpcAuthority))
                    problems.Add($"npcAuthority: {owner.Name}.{property.Name} is not the configuration's");
                continue;
            }
            if (!rules.TryGetValue(property.PropertyType, out var sources) || sources.Length != 1)
                continue;
            var expected = sources[0].GetValue(effective);
            var actual = property.GetValue(null);
            if (!Equals(expected, actual))
                problems.Add($"testing.{JsonNamingPolicy.CamelCase.ConvertName(sources[0].Name)}: {owner.Name}.{property.Name} is {actual}, " +
                    $"the configuration gives {expected}");
        }
        return problems;
    }

    /// <summary>
    /// The static properties of the server's types whose type is a <c>testing</c> rule's type (or the NPC authority's): the rule each
    /// process-wide owner runs with.
    /// </summary>
    internal static IEnumerable<(Type Owner, PropertyInfo Property)> RuleProperties()
    {
        var ruleTypes = typeof(TestingOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.PropertyType).Where(type => type.IsEnum).Append(typeof(NpcAuthorityOptions)).ToHashSet();
        foreach (var type in typeof(RuleFingerprint).Assembly.GetTypes())
        {
            if (type.ContainsGenericParameters || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                continue;
            foreach (var property in type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (ruleTypes.Contains(property.PropertyType) && property.GetMethod is not null && property.GetIndexParameters().Length == 0)
                    yield return (type, property);
        }
    }

    private static string HashOf(string path)
    {
        if (!File.Exists(path))
            return "absent";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
