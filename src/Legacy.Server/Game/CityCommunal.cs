using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// The communal crafting objects of the Markets (<see cref="CommunalTestingRule"/>): their handles, the 030A targets and the click's menu.
/// </summary>
public static class CityCommunal
{
    /// <summary>The client's most targets of one 030A.</summary>
    public const int TargetLimit = 32;

    /// <summary>The Communal Forge's Add Element, and the Communal Loom's Dye and Add Element.</summary>
    public const ushort ForgeTask = 300, DyeTask = 296, ElementTask = 297;

    /// <summary>A Market's communal handles, in the ordinals of its scene record.</summary>
    internal readonly record struct Objects(int Pot, int Loom, int Forge);

    /// <summary>The Wei, Wu and Shu Markets' communal objects by scene key.</summary>
    internal static IReadOnlyDictionary<int, Objects> Markets { get; } = new Dictionary<int, Objects>
    {
        [0x00030108] = new(0x01080003, 0x01080004, 0x01080005),
        [0x00030208] = new(0x02080003, 0x02080004, 0x02080005),
        [0x00030308] = new(0x03080003, 0x03080004, 0x03080005),
    };

    private static readonly ushort[] ForgeRows = [ForgeTask];
    private static readonly ushort[] LoomRows = [DyeTask, ElementTask];

    private static volatile CommunalTestingRule _rule = CommunalTestingRule.Off;

    public static CommunalTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != CommunalTestingRule.Off;

    /// <summary>The Communal Loom has its service: forgeLoom, with the gear tables and colours of testing.loom elementDye.</summary>
    public static bool Loom => _rule == CommunalTestingRule.ForgeLoom && HouseLoomDye.On;

    public static void Use(CommunalTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.communal must be off, forge or forgeLoom; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.communal (after testing.loom is set).</summary>
    public static string StartLine() => $"Communal crafting: {_rule} (" + _rule switch
    {
        CommunalTestingRule.Off =>
            "the Wu Market announces its Communal Pot, Loom and Forge as the scene file says, the Wei and Shu Markets do not; a click gets its bare 0A10",
        _ => "the Wei, Wu and Shu Markets announce the Communal Forge" + (Loom ? " and the Communal Loom" : "") +
             "; Forge: Add Element 300, 200 gold and 2 Ore per weapon level on every attempt, a third of the rate" +
             (Loom ? "; Loom: Dye 296 at a third and Add Element 297 at two thirds of the rate, 100 gold per +level (at least 100) on every attempt" : "") +
             (_rule == CommunalTestingRule.ForgeLoom && !Loom ? "; no Communal Loom: testing.loom is not elementDye" : "") +
             "; the Communal Pot has no service",
    } + ").";

    /// <summary>The rows of a communal object of a Market, or null when it has none under the rule.</summary>
    internal static IReadOnlyList<ushort>? RowsFor(int sceneKey, int target) =>
        !On || !Markets.TryGetValue(sceneKey, out var objects) ? null
        : target == objects.Forge ? ForgeRows
        : target == objects.Loom && Loom ? LoomRows
        : null;

    /// <summary>
    /// The scene's 030A targets: the scene file's, then the communal handles that have a service and are not among them, in the order of
    /// their ordinals.
    /// </summary>
    public static IReadOnlyList<int> TargetsFor(Scene scene, IReadOnlyList<int> others)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(others);
        if (!On || scene.Kind != SceneKind.Generic || !Markets.TryGetValue(scene.Key, out var objects))
            return scene.InteractionTargets;
        var added = new List<int>(2);
        if (Loom) added.Add(objects.Loom);
        added.Add(objects.Forge);
        added.RemoveAll(handle => scene.InteractionTargets.Contains(handle) || others.Contains(handle));
        if (added.Count == 0)
            return scene.InteractionTargets;
        if (scene.InteractionTargets.Count + others.Count + added.Count > TargetLimit)
        {
            ConsoleLog.Warning($"Communal crafting: scene 0x{scene.Key:X8} has {scene.InteractionTargets.Count + others.Count} targets; " +
                $"{added.Count} communal handle(s) above the client's {TargetLimit} are not announced.");
            return scene.InteractionTargets;
        }
        return [.. scene.InteractionTargets, .. added];
    }

    /// <summary>The object whose menu a player opened last: the rows it was sent and where.</summary>
    private sealed record Opened(int Account, int Character, int Scene, int Target, IReadOnlyList<ushort> Rows);

    private static readonly ConditionalWeakTable<GameSessionContext, Opened> Menus = new();

    /// <summary>A click (0A0E) on a communal object with a service: its menu 0A01.</summary>
    public static bool TryOpen(GameSessionContext session, Scene scene, int sequence, int target, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        Menus.Remove(session);
        if (session.PendingSceneKey != 0 || scene.Kind != SceneKind.Generic || scene.Key != session.CurrentSceneKey ||
            RowsFor(scene.Key, target) is not { } rows)
            return false;
        Menus.AddOrUpdate(session, new Opened(session.AccountId, session.CharacterId, scene.Key, target, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] communal object 0x{target:X8} in 0x{scene.Key:X8}: menu {string.Join(", ", rows)}.");
        result = GameProtocolResult.One(ClickMenu.Build(sequence, rows));
        return true;
    }

    /// <summary>True while the player's last opened communal menu is this object's, in this scene, with this row.</summary>
    internal static bool IsOpen(GameSessionContext session, int target, ushort task) =>
        Menus.TryGetValue(session, out var opened) && opened.Account == session.AccountId && opened.Character == session.CharacterId &&
        opened.Scene == session.CurrentSceneKey && session.PendingSceneKey == 0 && opened.Target == target && opened.Rows.Contains(task) &&
        RowsFor(opened.Scene, target)?.Contains(task) == true;
}
