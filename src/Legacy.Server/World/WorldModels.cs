namespace Legacy.Server.World;

public enum SceneKind : byte
{
    Generic = 0,
    House = 1,
    Type3 = 3,
    Type4 = 4,
    QuestRoom = 9,
    NativeBattleResults = 11,
    NativeBattleRoom = 12,
    BattlePreparation = 16
}

public sealed record SceneSpawn(short X, short Z, byte Height, byte Heading);

public sealed record SceneObject(
    byte Slot,
    ushort TemplateId,
    byte Orientation,
    ushort X,
    ushort Y,
    ushort Z);

public sealed record NpcInteraction(
    int Target,
    int? Script,
    short? ClientTask);

public sealed record Scene(
    string Id,
    string Description,
    int Key,
    SceneKind Kind,
    SceneSpawn Spawn,
    byte[] SceneDataHeader,
    IReadOnlyList<SceneObject> Objects,
    IReadOnlyList<int> StaticNpcScripts,
    IReadOnlyList<int> ClientScripts,
    IReadOnlyList<int> InteractionTargets,
    IReadOnlyList<NpcInteraction> NpcInteractions);

public sealed record WorldRoute(
    string From,
    int Target,
    string To,
    SceneSpawn? SpawnOverride);

public sealed class WorldSnapshot
{
    private readonly IReadOnlyDictionary<string, Scene> _scenesById;
    private readonly IReadOnlyDictionary<int, Scene> _scenesByKey;
    private readonly IReadOnlyDictionary<(string From, int Target), WorldRoute> _routes;
    private readonly Scene[] _scenes;

    public WorldSnapshot(
        Scene initialScene,
        IReadOnlyDictionary<string, Scene> scenesById,
        IReadOnlyDictionary<int, Scene> scenesByKey,
        IReadOnlyDictionary<(string From, int Target), WorldRoute> routes)
    {
        InitialScene = initialScene;
        _scenesById = scenesById;
        _scenesByKey = scenesByKey;
        _routes = routes;
        _scenes = scenesById.Values.ToArray();
    }

    public Scene InitialScene { get; }
    public IReadOnlyCollection<Scene> Scenes => _scenes;

    public bool TryGetScene(int key, out Scene scene)
        => _scenesByKey.TryGetValue(key, out scene!);

    public bool TryGetScene(string id, out Scene scene)
        => _scenesById.TryGetValue(id, out scene!);

    public bool TryGetRoute(string from, int target, out WorldRoute route)
        => _routes.TryGetValue((from, target), out route!);
}
