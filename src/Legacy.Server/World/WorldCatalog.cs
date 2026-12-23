using System.Globalization;
using System.Text.Json;

namespace Legacy.Server.World;

public static class WorldCatalog
{
    public static WorldSnapshot Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var document = JsonDocument.Parse(
            File.ReadAllBytes(path),
            new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        var root = document.RootElement;
        var version = RequiredInt(root, "version");
        if (version != 1)
            throw new InvalidDataException($"Unsupported scene-route version {version}.");
        var initialId = RequiredString(root, "initialScene");
        var scenesById = new Dictionary<string, Scene>(StringComparer.OrdinalIgnoreCase);
        var scenesByKey = new Dictionary<int, Scene>();

        foreach (var property in root.GetProperty("scenes").EnumerateObject())
        {
            var scene = ParseScene(property.Name, property.Value);
            if (!scenesById.TryAdd(scene.Id, scene) || !scenesByKey.TryAdd(scene.Key, scene))
                throw new InvalidDataException($"Duplicate scene ID or key for '{scene.Id}'.");
        }
        if (!scenesById.TryGetValue(initialId, out var initialScene))
            throw new InvalidDataException($"Initial scene '{initialId}' is not defined.");

        var routes = new Dictionary<(string From, int Target), WorldRoute>();
        foreach (var element in root.GetProperty("routes").EnumerateArray())
        {
            var from = RequiredString(element, "from");
            var to = RequiredString(element, "to");
            var target = ParseIdentifier(RequiredString(element, "target"));
            if (!scenesById.ContainsKey(from) || !scenesById.ContainsKey(to))
                throw new InvalidDataException($"Route '{from}' -> '{to}' refers to an unknown scene.");
            var destination = scenesById[to];
            var spawn = HasAnySpawnOverride(element)
                ? new SceneSpawn(
                    CheckedInt16(OptionalInt(element, "x", destination.Spawn.X), "x"),
                    CheckedInt16(OptionalInt(element, "z", destination.Spawn.Z), "z"),
                    CheckedByte(OptionalInt(element, "y", destination.Spawn.Height), "y"),
                    CheckedByte(OptionalInt(element, "heading", destination.Spawn.Heading), "heading"))
                : null;
            var route = new WorldRoute(from, target, to, spawn);
            if (!routes.TryAdd((from, target), route))
                throw new InvalidDataException($"Duplicate route for '{from}' target 0x{target:X8}.");
        }

        return new WorldSnapshot(initialScene, scenesById, scenesByKey, routes);
    }

    private static Scene ParseScene(string id, JsonElement element)
    {
        var key = ParseIdentifier(RequiredString(element, "key"));
        var inferredKind = (byte)((uint)key >> 24) switch
        {
            1 => SceneKind.House,
            3 => SceneKind.Type3,
            4 => SceneKind.Type4,
            _ => SceneKind.Generic
        };
        var kind = element.TryGetProperty("kind", out var kindElement)
            ? (kindElement.GetString() ?? string.Empty).ToLowerInvariant() switch
            {
                "generic" => SceneKind.Generic,
                "house" => SceneKind.House,
                "type3" => SceneKind.Type3,
                "type4" => SceneKind.Type4,
                "native-battle-room" => SceneKind.NativeBattleRoom,
                "quest-room" => SceneKind.QuestRoom,
                "native-battle-results" => SceneKind.NativeBattleResults,
                "battle-preparation" => SceneKind.BattlePreparation,
                _ => throw new InvalidDataException($"Scene '{id}' has an unknown kind.")
            }
            : inferredKind;
        var spawnElement = element.GetProperty("spawn");
        var spawn = new SceneSpawn(
            CheckedInt16(RequiredInt(spawnElement, "x"), "x"),
            CheckedInt16(RequiredInt(spawnElement, "z"), "z"),
            CheckedByte(RequiredInt(spawnElement, "height"), "height"),
            CheckedByte(RequiredInt(spawnElement, "heading"), "heading"));
        var header = element.TryGetProperty("sceneDataHeader", out var headerElement)
            ? ParseHexBytes(headerElement.GetString() ?? string.Empty)
            : [];
        if (kind == SceneKind.House && header.Length != 10)
            throw new InvalidDataException($"House scene '{id}' requires a 10-byte data header.");

        var objects = new List<SceneObject>();
        if (element.TryGetProperty("sceneObjects", out var objectsElement))
        {
            var occupiedSlots = new HashSet<byte>();
            foreach (var item in objectsElement.EnumerateArray())
            {
                var sceneObject = new SceneObject(
                    CheckedByte(RequiredInt(item, "slot"), "slot"),
                    CheckedUInt16(RequiredInt(item, "templateId"), "templateId"),
                    CheckedByte(RequiredInt(item, "orientation"), "orientation"),
                    CheckedUInt16(RequiredInt(item, "x"), "x"),
                    CheckedUInt16(RequiredInt(item, "y"), "y"),
                    CheckedUInt16(RequiredInt(item, "z"), "z"));
                if (sceneObject.Slot == byte.MaxValue || !occupiedSlots.Add(sceneObject.Slot))
                    throw new InvalidDataException($"Scene '{id}' has an invalid or duplicate object slot.");
                objects.Add(sceneObject);
            }
        }

        var interactions = new List<NpcInteraction>();
        if (element.TryGetProperty("npcInteractions", out var interactionsElement))
        {
            foreach (var item in interactionsElement.EnumerateArray())
            {
                interactions.Add(new NpcInteraction(
                    ParseIdentifier(RequiredString(item, "target")),
                    item.TryGetProperty("script", out var script) ? script.GetInt32() : null,
                    item.TryGetProperty("clientTask", out var task)
                        ? checked((short)task.GetInt32())
                        : null));
            }
        }

        return new Scene(
            id,
            element.TryGetProperty("description", out var description)
                ? description.GetString() ?? string.Empty
                : string.Empty,
            key,
            kind,
            spawn,
            header,
            objects,
            ReadIntArray(element, "staticNpcScripts"),
            ReadIntArray(element, "clientScripts"),
            ReadIdentifierArray(element, "interactionTargets"),
            interactions);
    }

    private static IReadOnlyList<int> ReadIntArray(JsonElement parent, string name)
        => !parent.TryGetProperty(name, out var element)
            ? []
            : element.EnumerateArray().Select(item => item.GetInt32()).ToArray();

    private static IReadOnlyList<int> ReadIdentifierArray(JsonElement parent, string name)
        => !parent.TryGetProperty(name, out var element)
            ? []
            : element.EnumerateArray()
                .Select(item => ParseIdentifier(item.GetString() ?? string.Empty))
                .ToArray();

    private static byte[] ParseHexBytes(string value)
        => Convert.FromHexString(value.Replace(" ", string.Empty, StringComparison.Ordinal));

    private static int ParseIdentifier(string value)
    {
        if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new InvalidDataException($"'{value}' is not a hexadecimal identifier.");
        }
        return unchecked((int)parsed);
    }

    private static string RequiredString(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? throw new InvalidDataException($"'{name}' is null.")
            : throw new InvalidDataException($"Missing string '{name}'.");

    private static int RequiredInt(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed)
            ? parsed
            : throw new InvalidDataException($"Missing integer '{name}'.");

    private static int OptionalInt(JsonElement parent, string name, int fallback)
        => parent.TryGetProperty(name, out var value) ? value.GetInt32() : fallback;

    private static bool HasAnySpawnOverride(JsonElement element)
        => element.TryGetProperty("x", out _) || element.TryGetProperty("y", out _) ||
           element.TryGetProperty("z", out _) || element.TryGetProperty("heading", out _);

    private static byte CheckedByte(int value, string name)
        => value is >= byte.MinValue and <= byte.MaxValue
            ? (byte)value
            : throw new InvalidDataException($"'{name}' is outside the byte range.");

    private static short CheckedInt16(int value, string name)
        => value is >= short.MinValue and <= short.MaxValue
            ? (short)value
            : throw new InvalidDataException($"'{name}' is outside the Int16 range.");

    private static ushort CheckedUInt16(int value, string name)
        => value is >= ushort.MinValue and <= ushort.MaxValue
            ? (ushort)value
            : throw new InvalidDataException($"'{name}' is outside the UInt16 range.");
}
