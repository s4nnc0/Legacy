using System.Collections.Frozen;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary><see cref="CampaignMapsTestingRule"/>: the map of a Campaign battle, drawn from the maps of its battlefield.</summary>
public static class CampaignMaps
{
    /// <summary>The maps of the three battlefields in ordinary melee.</summary>
    internal static FrozenDictionary<byte, byte[]> FullPools { get; } = new Dictionary<byte, byte[]>
    {
        [CampaignWorld.LingLing] = [2, 4, 5, 7, 11, 12],
        [CampaignWorld.RuXuKou] = [0, 1, 2, 4, 7, 8, 9, 10, 12],
        [CampaignWorld.ChangBan] = [0, 1, 4, 6, 7, 8, 9, 11],
    }.ToFrozenDictionary();

    /// <summary>
    /// The maps a room draws from: those of <see cref="FullPools"/> without an enemy Tower base (Forest 4, Mountain Path 6, Marsh 7, River
    /// Port 12).
    /// </summary>
    internal static FrozenDictionary<byte, byte[]> Pools { get; } = new Dictionary<byte, byte[]>
    {
        [CampaignWorld.LingLing] = [4, 7, 12],
        [CampaignWorld.RuXuKou] = [4, 7, 12],
        [CampaignWorld.ChangBan] = [4, 6, 7],
    }.ToFrozenDictionary();

    /// <summary>The places of event 32 and of event 29 (a tenth, which the client cuts at 0x4F).</summary>
    internal const int ParticipantLimit = 800, GroupLimit = 800;

    /// <summary>The Life of a whole group: event 29's reader cuts it at 0x15E0.</summary>
    internal const int GroupLife = 5600;

    /// <summary>
    /// Scene slots kept free for the objects a map adds beside its table and its bases (as <see cref="BattleLayoutRandomizer"/> keeps
    /// them).
    /// </summary>
    internal const int SpareSceneSlots = 12;

    /// <summary>The pools of one layouts object after the check.</summary>
    private sealed record Checked(CampaignMeleeLayouts Layouts, FrozenDictionary<byte, byte[]> Maps);

    private static volatile CampaignMapsTestingRule _rule = CampaignMapsTestingRule.Fixed;
    private static Checked? _checked;

    /// <summary>The rule of every room made afterwards (testing.campaignMaps, set once at start).</summary>
    public static CampaignMapsTestingRule Rule => _rule;

    public static bool On => _rule == CampaignMapsTestingRule.Pool;

    /// <summary>What a seeded draw adds to the room's handle.</summary>
    internal static int RestartOffset { get; set; } = FreshOffset();

    internal static int FreshOffset() => Random.Shared.Next(int.MinValue, int.MaxValue);

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CampaignMapsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.campaignMaps must be fixed or pool; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.campaignMaps; under pool the maps that passed the check of the loaded layouts.</summary>
    public static string StartLine() => On
        ? $"Campaign maps: Pool ({string.Join(", ", Pools.Keys.Order().Select(battlefield => $"{NameOf(battlefield)} {MapsText(battlefield)}"))}" +
          "; drawn once for each room, the room shows ?; the maps with an enemy Tower base are left out)."
        : "Campaign maps: Fixed (one map for each battlefield).";

    private static string MapsText(byte battlefield) => For(battlefield, CampaignRoomProtocol.Layouts) is { Length: > 0 } maps
        ? string.Join("/", maps) : $"none, map {CampaignRoomProtocol.MapFor(battlefield)} stays";

    /// <summary>The name of a battlefield of the pools.</summary>
    internal static string NameOf(byte battlefield) => battlefield switch
    {
        CampaignWorld.LingLing => "Ling Ling",
        CampaignWorld.RuXuKou => "Ru Xu Kou",
        CampaignWorld.ChangBan => "Chang Ban",
        _ => $"battlefield {battlefield}",
    };

    /// <summary>
    /// The map of a new room: one of the battlefield's checked maps, each as likely, or <see cref="CampaignRoomProtocol.MapFor"/> when it
    /// has none.
    /// </summary>
    internal static byte Pick(long connection, byte battlefield, int handle, CampaignMeleeLayouts layouts)
    {
        var maps = For(battlefield, layouts);
        if (maps.Length == 0)
        {
            var map = CampaignRoomProtocol.MapFor(battlefield);
            ConsoleLog.Info($"Game[{connection}] Campaign room 0x{handle:X8}: map {map} {MeleeMaps.NameOf(map)}, the fixed one ({NameOf(battlefield)} has no pool).");
            return map;
        }
        var drawn = maps[BattleAiSeeds.On
            ? BattleLayoutRandomizer.SeededDraw(unchecked(handle + RestartOffset), maps.Length)
            : Random.Shared.Next(maps.Length)];
        ConsoleLog.Info($"Game[{connection}] Campaign room 0x{handle:X8}: map {drawn} {MeleeMaps.NameOf(drawn)} of the {NameOf(battlefield)} pool ({maps.Length} maps).");
        return drawn;
    }

    /// <summary>The room's configuration shows "?" for its map: wire 111 = 1.</summary>
    internal static void Hide(byte[] configuration) => configuration[MeleeMaps.RandomOffset] = 1;

    /// <summary>
    /// The maps of a battlefield that passed the check of <paramref name="layouts"/>; empty for a battlefield without a pool.
    /// </summary>
    internal static byte[] For(byte battlefield, CampaignMeleeLayouts layouts)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        var known = Volatile.Read(ref _checked);
        if (known is null || !ReferenceEquals(known.Layouts, layouts))
            known = Check(layouts, known);
        return known.Maps.TryGetValue(battlefield, out var maps) ? maps : [];
    }

    /// <summary>The check of every map of the pools, once for a layouts object, with one warning for each map that is left out.</summary>
    private static Checked Check(CampaignMeleeLayouts layouts, Checked? before)
    {
        var refused = Pools.Values.SelectMany(maps => maps).Distinct().Order()
            .Select(map => (Map: map, Reason: Refusal(layouts, map, BattleSceneObjects.Of(map, CampaignRoomProtocol.Variant))))
            .Where(item => item.Reason is not null).ToDictionary(item => item.Map, item => item.Reason!);
        var fresh = new Checked(layouts, Pools.ToFrozenDictionary(pool => pool.Key, pool => pool.Value.Where(map => !refused.ContainsKey(map)).ToArray()));
        // Two first rooms at once: one of them keeps its answer and writes the warnings, the other takes it when it is of the same layouts.
        if (Interlocked.CompareExchange(ref _checked, fresh, before) is var other && !ReferenceEquals(other, before))
            return other is not null && ReferenceEquals(other.Layouts, layouts) ? other : fresh;
        foreach (var (map, reason) in refused)
            ConsoleLog.Warning($"Campaign maps: map {map} {MeleeMaps.NameOf(map)} is left out of the pools: {reason}.");
        return fresh;
    }

    /// <summary>
    /// Why a Campaign battle cannot be played on a map (variant 0), or null: the bounds of what the bootstrap and the events 29 and 32
    /// carry, and an enemy base to capture.
    /// </summary>
    internal static string? Refusal(CampaignMeleeLayouts layouts, byte map, IReadOnlyList<BattleSceneObject> scene)
    {
        const byte variant = CampaignRoomProtocol.Variant;
        if (!layouts.TryGetObjects(map, variant, out var rows) || rows.Count == 0)
            return "no troop table";
        if (rows.Any(row => row.ObjectId > S2CLayout.LastObject) || rows.Select(row => row.ObjectId).Distinct().Count() != rows.Count)
            return "an object above 0x2FF or twice";
        if (rows.FirstOrDefault(row => CampaignNpcSource.TeamOfObject(row.ObjectId) != row.Team) is { } stray)
            return $"object {stray.ObjectId} in section {stray.Team}";
        for (var index = 0; index < CampaignBattlePlan.ParticipantCount; index++)
        {
            var team = CampaignBattlePlan.TeamOf(index);
            if (!layouts.TryGetParticipant(map, variant, team, index / 2, out var place) ||
                rows.Count(row => row.Prototype == place.Prototype && row.Team == team) != 1)
                return $"participant {index} has no place of its own";
            if (place.Placeholder)
                return $"participant {index} is a placeholder";
            if (place.X >= ParticipantLimit || place.Z >= ParticipantLimit || place.Heading > 7)
                return $"participant {index} at {place.X}/{place.Z} heading {place.Heading}";
        }
        if (!layouts.TryGetBases(map, variant, out var bases) || bases.Count == 0)
            return "no base table";
        if (bases.Any(item => item.CellX is < 0 or > 15 || item.CellZ is < 0 or > 15) ||
            bases.Select(item => (item.CellX, item.CellZ)).Distinct().Count() != bases.Count)
            return "two bases in one cell or a cell outside the grid";
        if (!bases.Any(item => item is { Owner: 2, IsSupply: false, IsFake: false }))
            return "no enemy base to capture";
        var groups = CampaignNpcPlanner.Plan(layouts, map, variant, bases);
        foreach (var item in bases)
            if (groups.Count(group => group.Base == item.Index && group.Team == (item.Owner == 3 ? 2 : item.Owner - 1)) != CampaignGarrisons.UnitCount(item.Type))
                return $"base {item.Index} without its whole garrison";
        if (groups.FirstOrDefault(group => group.GroupSize is < 1 or > 9 || group.LeaderHealth is 0 or > 1600 ||
                group.LeaderHealth + (group.GroupSize - 1) * group.SubordinateHealth > GroupLife || group.Heading > 7 ||
                group.X is < 0 or >= GroupLimit || group.Z is < 0 or >= GroupLimit) is { } bad)
            return $"object {bad.ObjectId} is no group of event 29";
        var structures = bases.Sum(item => BattleBaseStructures.Allocate([], [item], map).Count);
        return scene.Count + structures + SpareSceneSlots > BattleSceneObjects.MaximumObjects
            ? $"{scene.Count} scene objects and {structures} structures" : null;
    }
}
