using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// The terrains of the Marshal's Melee and the Clerk's Mock Battle and the time limit of each (<see cref="MeleeMapsTestingRule"/>).
/// </summary>
public static class MeleeMaps
{
    /// <summary>The create panel's own first entry: "Random", which is never a map.</summary>
    public const byte Random = 0x15;

    /// <summary>The thirteen retail 4v4 terrains in the order of the row (the Mock Battle's too).</summary>
    private static readonly byte[] RetailMaps = [0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 19];

    /// <summary>The Mock Battle's terrains under all: the retail thirteen, then Cave, Cursed Mountain, Wetlands, Fortress.</summary>
    private static readonly byte[] AllMockMaps = [.. RetailMaps, 3, 13, 14, 15];

    private static readonly byte[] ExpandedMockMaps = [.. AllMockMaps, 16, 17, 18];
    private static readonly byte[] ExpandedMeleeMaps = [.. RetailMaps, 14, 15, 16, 17, 18];

    private static readonly int[] Minutes = [11, 9, 13, 13, 11, 13, 13, 13, 13, 13, 15, 15, 15, 11, 13, 15, 11, 11, 11, 13, 0];

    /// <summary>The terrain names of LoadData 4001 table 2 (#1 + map).</summary>
    private static readonly string[] Names =
    [
        "Plains", "Gate", "Linked Ships", "Cave", "Forest", "Wall", "Mountain Path", "Marsh", "Castle", "Stronghold",
        "Mountain Range", "Island", "River Port", "Cursed Mountain", "Wetlands", "Fortress", "Battleship", "Shui Xian Village",
        "Ya Castle", "Stronghold 2", "Burning Fields",
    ];

    private static volatile MeleeMapsTestingRule _rule = MeleeMapsTestingRule.Today;

    /// <summary>The terrains of the Melee and the Mock Battle (testing.meleeMaps).</summary>
    public static MeleeMapsTestingRule Rule => _rule;

    public static bool Wide => _rule != MeleeMapsTestingRule.Today;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void Use(MeleeMapsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.meleeMaps must be today, retail, all or allMaps.");
        _rule = rule;
    }

    /// <summary>The terrains a kind offers now, in the order of its row.</summary>
    public static IReadOnlyList<byte> For(PvpKind kind) => For(kind, _rule);

    /// <summary>The terrains a kind offers under a rule.</summary>
    public static IReadOnlyList<byte> For(PvpKind kind, MeleeMapsTestingRule rule)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (rule == MeleeMapsTestingRule.Today || !(ReferenceEquals(kind, PvpKind.Melee) || ReferenceEquals(kind, PvpKind.Mock)))
            return kind.Maps;
        if (rule == MeleeMapsTestingRule.AllMaps)
            return ReferenceEquals(kind, PvpKind.Mock) ? ExpandedMockMaps : ExpandedMeleeMaps;
        return rule == MeleeMapsTestingRule.All && ReferenceEquals(kind, PvpKind.Mock) ? AllMockMaps : RetailMaps;
    }

    /// <summary>The time limit of a kind's room and battle on a map now, in seconds.</summary>
    public static int TimeFor(PvpKind kind, byte map) => TimeFor(kind, map, _rule);

    /// <summary>The time limit on a map under a rule.</summary>
    public static int TimeFor(PvpKind kind, byte map, MeleeMapsTestingRule rule)
    {
        ArgumentNullException.ThrowIfNull(kind);
        var maps = For(kind, rule);
        return ReferenceEquals(maps, kind.Maps) || !maps.Contains(map) ? kind.TimeLimitSeconds : Minutes[map] * 60;
    }

    /// <summary>The terrain name of LoadData 4001 table 2, or the id.</summary>
    public static string NameOf(byte map) => map < Names.Length ? Names[map] : $"map {map}";

    /// <summary>The thirteen retail 4v4 terrains in the row's order (<see cref="MeleeMapsTestingRule.Retail"/>).</summary>
    public static IReadOnlyList<byte> RetailTerrains => RetailMaps;

    /// <summary>One of the thirteen retail 4v4 terrains.</summary>
    public static bool IsRetailTerrain(byte map) => Array.IndexOf(RetailMaps, map) >= 0;

    /// <summary>
    /// Configuration wire 111: nonzero when the create panel's "Random" (0x15) is the pick, which leaves wire 56 at the map marked before.
    /// </summary>
    public const int RandomOffset = 111;

    /// <summary>Hook: the index of the pick in the kind's list, given the list's length; null picks uniformly.</summary>
    internal static Func<int, int>? PickHook { get; set; }

    /// <summary>One of the kind's offered terrains (<see cref="For(PvpKind)"/>), each as likely.</summary>
    internal static byte Pick(PvpKind kind, bool fieldOnly = false)
    {
        var maps = For(kind);
        if (fieldOnly && _rule == MeleeMapsTestingRule.AllMaps)
            maps = maps.Where(map => !BaseFree(map)).ToArray();
        return maps[PickHook is { } pick ? pick(maps.Count) : System.Random.Shared.Next(maps.Count)];
    }

    internal static byte? RandomPick(PvpKind kind, byte mode, ReadOnlySpan<byte> configuration) =>
        Wide && !kind.IsArena && mode == kind.RoomMode && configuration.Length > RandomOffset && configuration[RandomOffset] != 0
            ? Pick(kind, configuration.Length > ArenaWireCodec.VictoryConditionOffset &&
                MeleeObjectives.Keeps(mode, configuration[ArenaWireCodec.VictoryConditionOffset])) : null;

    // These three terrains have no capturable bases and use the fixed layout as in Arena.
    private static bool BaseFree(byte map) => map is 16 or 17 or 18;

    internal static bool ConfrontOnly(byte mode, byte map) =>
        _rule == MeleeMapsTestingRule.AllMaps && mode is 0 or 1 && BaseFree(map);

    /// <summary>
    /// The 0803 configuration with the picked terrain at wire 56 and wire 111 kept, so that the room shows "?" and "??:??".
    /// </summary>
    internal static byte[] RandomRequest(long connection, PvpKind kind, ReadOnlySpan<byte> configuration, byte map)
    {
        var request = configuration.ToArray();
        var marked = request[ArenaWireCodec.MapOffset];
        request[ArenaWireCodec.MapOffset] = map;
        ConsoleLog.Info($"Game[{connection}] {kind.Name} 0803: Random (wire 111 = {request[RandomOffset]}): map {map} {NameOf(map)} " +
            $"{TimeFor(kind, map) / 60}:{TimeFor(kind, map) % 60:00} of [{string.Join(", ", For(kind))}] for the room (the panel's marked " +
            $"map {marked} is not played); the room shows ? and ??:?? until the battle.");
        return request;
    }

    internal static byte[] HiddenRequest(byte[] request)
    {
        var copy = request.ToArray();
        copy[RandomOffset] = 1;
        return copy;
    }

    /// <summary>The 21 dwords of 0801 (indexed by map, 60 units a second): each offered map's own time.</summary>
    internal static int[] PreviewTimes(PvpKind kind)
    {
        var times = new int[ArenaWireCodec.PreviewDwordCount];
        foreach (var map in For(kind))
            times[map] = TimeFor(kind, map) * ArenaWireCodec.PreviewUnitsPerSecond;
        return times;
    }

    /// <summary>1B01: result 0 and the 20-byte list of the offered maps, ended by 0xFF.</summary>
    internal static byte[] BuildMockMaps(int sequence, PvpKind kind)
    {
        var maps = For(kind);
        if (maps.Count is 0 or > ArenaWireCodec.MapListLength)
            throw new ArgumentOutOfRangeException(nameof(kind));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ConfrontWireCodec.MockMapsRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        for (var index = 0; index < ArenaWireCodec.MapListLength; index++)
            writer.WriteByte(index < maps.Count ? maps[index] : (byte)0xFF);
        return writer.ToArray();
    }

    internal static int RoomSeconds(byte mode, byte map, int seconds) =>
        seconds > 0 && PvpKind.ForRoomMode(mode) is { IsArena: false } kind ? TimeFor(kind, map) : seconds;

    /// <summary>An 0803 of the kind's room mode (wire 6) on a map it offers (wire 56); never the Arena's.</summary>
    internal static bool Admits(PvpKind kind, byte mode, byte map) =>
        !kind.IsArena && mode == kind.RoomMode && For(kind).Contains(map);

    /// <summary>The offered terrains of a kind with their times.</summary>
    public static string Describe(PvpKind kind) =>
        string.Join(", ", For(kind).Select(map => $"{map} {NameOf(map)} {TimeFor(kind, map) / 60}:{TimeFor(kind, map) % 60:00}"));

    /// <summary>The line of a reply that carries the terrains (0801, 1201, 1B01).</summary>
    internal static void Log(long connection, PvpKind kind, string reply) =>
        ConsoleLog.Info($"Game[{connection}] {kind.Name} maps offered ({JsonName(_rule)}, {reply}): {Describe(kind)}.");

    public static string StartLine(MeleeMapsTestingRule rule) => rule switch
    {
        MeleeMapsTestingRule.Retail =>
            "Melee maps: retail (Melee and Mock offer the 13 retail 4v4 terrains, the time by the map: " + Minutes13() +
            "; Random and Quick Melee: one of these, picked when the room is made, shown as ? and ??:?? until the battle; the Arena " +
            "keeps its own).",
        MeleeMapsTestingRule.All =>
            "Melee maps: all (Melee offers the 13 retail 4v4 terrains, the time by the map: " + Minutes13() + "; Mock these and " +
            "3 Cave 13, 13 Cursed Mountain 11, 14 Wetlands 13, 15 Fortress 15 min; Random and Quick Melee: one of the kind's, " +
            "picked when the room is made, shown as ? and ??:?? until the battle; the " +
            "Arena keeps its own).",
        MeleeMapsTestingRule.AllMaps =>
            "Melee maps: allMaps (Mock offers 20, Melee offers 18; Cave and Cursed Mountain excluded from Melee because " +
            "the client forces incompatible objectives there; Battleship, Shui Xian Village and Ya Castle are Confront-only; " +
            "existing field map durations unchanged; Arena unchanged).",
        _ => "Melee maps: today (Melee and Mock offer 0 Plains, 9 Stronghold and 19 Stronghold 2, 11 min each).",
    };

    private static string Minutes13() => string.Join(", ", RetailMaps.Select(map => $"{map} {NameOf(map)} {Minutes[map]}")) + " min";

    private static string JsonName(MeleeMapsTestingRule rule) => rule switch
    {
        MeleeMapsTestingRule.Retail => "retail",
        MeleeMapsTestingRule.All => "all",
        MeleeMapsTestingRule.AllMaps => "allMaps",
        _ => "today",
    };
}
