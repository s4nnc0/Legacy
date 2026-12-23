using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="HouseLayoutTestingRule.Template"/>: the House furniture rows a character stores at its creation.</summary>
public static class NewCharacterFurniture
{
    /// <summary>The scene of <c>scene-routes.json</c> that holds the template.</summary>
    public const string SceneName = "house";

    /// <summary>The key of the template beside "sceneObjects".</summary>
    public const string TemplateKey = "newCharacterFurniture";

    private static readonly string[] RowKeys = ["slot", "templateId", "orientation", "x", "y", "z"];

    private static HouseLayoutTestingRule _rule = HouseLayoutTestingRule.Starter;
    private static HouseFurnitureItem[]? _template;

    /// <summary>
    /// The rule of every character created afterwards (set once at start, both roles); a value outside the enum is refused.
    /// </summary>
    public static void Use(HouseLayoutTestingRule rule) =>
        _rule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.houseLayout must be starter or template.");

    public static HouseLayoutTestingRule Rule => _rule;

    public static bool Active => _rule == HouseLayoutTestingRule.Template;

    /// <summary>A copy of the loaded template, null when none is loaded.</summary>
    public static IReadOnlyList<HouseFurnitureItem>? Template => _template?.Select(item => item.Snapshot()).ToArray();

    /// <summary>The start line of <paramref name="rule"/> (no I/O: the Battle role writes the same line).</summary>
    public static string StartLine(HouseLayoutTestingRule rule) => $"House layout of new characters: {rule} (" +
        (rule == HouseLayoutTestingRule.Template
            ? $"a character stores the rows of scene-routes.json {SceneName}.{TemplateKey} at its creation; the characters created " +
              "before keep theirs; a storage failure leaves it on the starter roster with one warning"
            : "a new character has no rows; its House shows the starter roster of sceneObjects") + ").";

    public static void LoadTemplate(string sceneRoutesPath)
    {
        if (!Active)
        {
            _template = null;
            return;
        }
        _template = [.. ReadTemplate(sceneRoutesPath)];
    }

    /// <summary>Forgets the loaded template.</summary>
    internal static void Unload() => _template = null;

    /// <summary>The template of a routes file, ordered by slot.</summary>
    public static IReadOnlyList<HouseFurnitureItem> ReadTemplate(string sceneRoutesPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneRoutesPath);
        using var document = JsonDocument.Parse(File.ReadAllBytes(sceneRoutesPath),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("scenes", out var scenes) ||
            scenes.ValueKind != JsonValueKind.Object || !scenes.TryGetProperty(SceneName, out var house) ||
            house.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{sceneRoutesPath}: no scene \"{SceneName}\" for testing.houseLayout template.");
        if (!house.TryGetProperty(TemplateKey, out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{sceneRoutesPath}: scene \"{SceneName}\" has no \"{TemplateKey}\" array for testing.houseLayout template.");
        if (!house.TryGetProperty("sceneObjects", out var starter) || starter.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{sceneRoutesPath}: scene \"{SceneName}\" has no \"sceneObjects\" array to check \"{TemplateKey}\" against.");
        var count = rows.GetArrayLength();
        if (count is 0 or > byte.MaxValue)
            throw new InvalidDataException($"{TemplateKey} holds {count} rows; the House has slots 0..254 and the template needs at least one.");
        var items = new List<HouseFurnitureItem>(count);
        var slots = new HashSet<byte>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{TemplateKey}: every row is an object.");
            foreach (var property in row.EnumerateObject())
                if (!RowKeys.Contains(property.Name, StringComparer.Ordinal))
                    throw new InvalidDataException($"{TemplateKey}: unknown key \"{property.Name}\" (allowed: {string.Join(", ", RowKeys)}).");
            var item = new HouseFurnitureItem(
                (byte)Field(row, "slot", byte.MaxValue),
                new byte[HouseFurnitureItem.WirePrefixLength],
                (byte)Field(row, "orientation", byte.MaxValue),
                (ushort)Field(row, "templateId", ushort.MaxValue),
                (ushort)Field(row, "x", ushort.MaxValue),
                (ushort)Field(row, "y", ushort.MaxValue),
                (ushort)Field(row, "z", ushort.MaxValue));
            item.Validate();
            if (!FurnitureStorageWireCodec.IsLegalPlacement(item))
                throw new InvalidDataException($"{TemplateKey}: slot {item.Slot} is not a legal placement.");
            if (!slots.Add(item.Slot))
                throw new InvalidDataException($"{TemplateKey}: slot {item.Slot} is given twice.");
            items.Add(item);
        }
        var expected = starter.EnumerateArray()
            .Select(item => (Slot: Field(item, "slot", byte.MaxValue), Template: Field(item, "templateId", ushort.MaxValue)))
            .OrderBy(pair => pair.Slot).ToArray();
        var actual = items.Select(item => (Slot: (int)item.Slot, Template: (int)item.TemplateId)).OrderBy(pair => pair.Slot).ToArray();
        if (!expected.SequenceEqual(actual))
            throw new InvalidDataException($"{TemplateKey}: the (slot, template) pairs [{string.Join(", ", actual)}] are not those of " +
                $"sceneObjects [{string.Join(", ", expected)}]; the client's editor keeps each slot's template.");
        return [.. items.OrderBy(item => item.Slot)];
    }

    public static Character? Apply(IGameRepository repository, Character? created)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (ProgressionRules.Retail) return Scenario.RetailHouse.Apply(repository, created);
        if (!Active || created is null || created.HouseFurniture is not null || _template is not { } template)
            return created;
        try
        {
            var furnished = repository.UpdateHouseFurniture(created.AccountId, created.Id, template);
            if (furnished is null)
            {
                ConsoleLog.Warning($"House layout: character '{created.Name}' (ID {created.Id}) was not found for its {template.Length} " +
                    "template rows; it keeps the starter roster.");
                return created;
            }
            ConsoleLog.Info($"House layout: character '{furnished.Name}' (ID {furnished.Id}) starts with the {template.Length} rows of " +
                $"{SceneName}.{TemplateKey}.");
            return furnished;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"House layout: the {template.Length} template rows of character '{created.Name}' (ID {created.Id}) were " +
                $"not stored ({failure.GetType().Name}: {failure.Message}); it keeps the starter roster.");
            return created;
        }
    }

    private static int Field(JsonElement row, string name, int maximum)
    {
        if (!row.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new InvalidDataException($"{TemplateKey}: a row has no whole number \"{name}\".");
        if (number < 0 || number > maximum)
            throw new InvalidDataException($"{TemplateKey}: \"{name}\" {number} is outside 0..{maximum}.");
        return number;
    }
}
