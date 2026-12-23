using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The terrains of the Sergeant's Arena (<see cref="ArenaMapsTestingRule"/>).</summary>
public static partial class ArenaProtocol
{
    /// <summary>Stronghold, the Confront terrain of layout entry 77 (map 9 × 8 + variant 5).</summary>
    public const byte StrongholdMap = 9;

    /// <summary>Stronghold 2, the Confront terrain of layout entry 157.</summary>
    public const byte StrongholdTwoMap = 19;

    private static readonly byte[] ShuiXianMaps = [ArenaWireCodec.ShuiXianVillage];
    private static readonly byte[] StrongholdMaps = [ArenaWireCodec.ShuiXianVillage, StrongholdMap];
    private static readonly byte[] BothStrongholdMaps = [ArenaWireCodec.ShuiXianVillage, StrongholdMap, StrongholdTwoMap];

    /// <summary>Shui Xian Village first, then the thirteen retail 4v4 Melee terrains in the row's order.</summary>
    private static readonly byte[] RetailMeleeMaps = [ArenaWireCodec.ShuiXianVillage, .. MeleeMaps.RetailTerrains];

    /// <summary>Shui Xian Village first, then every other map the panel can list but 20 Burning Fields (allMaps).</summary>
    private static readonly byte[] AllMapsArena = [ArenaWireCodec.ShuiXianVillage, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 19];

    /// <summary>The maps of allMaps with bases and type-3 officer rows: the thirteen retail terrains and 3, 13, 14, 15.</summary>
    private static readonly byte[] AllMapsFields = [.. MeleeMaps.RetailTerrains, 3, 13, 14, 15];

    /// <summary>
    /// An Arena on this map is played on the Melee Confront's field under allMaps (bases, garrisons, the officers named, their Life and
    /// bodyguards).
    /// </summary>
    internal static bool AllMapsField(byte map) => Array.IndexOf(AllMapsFields, map) >= 0;

    private static volatile ArenaMapsTestingRule _arenaMaps = ArenaMapsTestingRule.ShuiXian;

    /// <summary>The terrains of the Arena (testing.arenaMaps).</summary>
    public static ArenaMapsTestingRule ArenaMapsRule => _arenaMaps;

    /// <summary>Refuses, as the start does, a value the enum does not define; the rule stays as it was.</summary>
    public static void UseArenaMaps(ArenaMapsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.arenaMaps must be shuiXian, stronghold, bothStrongholds or retailMelee.");
        _arenaMaps = rule;
    }

    public static string ArenaMapsStartLine(ArenaMapsTestingRule rule) => rule switch
    {
        ArenaMapsTestingRule.Stronghold =>
            "Arena maps: stronghold (17 Shui Xian Village, 9 Stronghold; on 9 the melee field: bases, garrisons, structures, " +
            $"officers' names, Life and guards; Arena rules: mode 16, upgrades 3, {ArenaWireCodec.ArenaSeconds / 60} min, Arena Results).",
        ArenaMapsTestingRule.BothStrongholds =>
            "Arena maps: bothStrongholds (17 Shui Xian Village, 9 Stronghold, 19 Stronghold 2; on 9/19 the melee field: bases, " +
            $"garrisons, structures, officers' names, Life and guards; Arena rules: mode 16, upgrades 3, {ArenaWireCodec.ArenaSeconds / 60} " +
            "min, Arena Results).",
        ArenaMapsTestingRule.RetailMelee =>
            "Arena maps: retailMelee (17 Shui Xian Village and the 13 retail 4v4 Melee terrains " +
            string.Join(", ", MeleeMaps.RetailTerrains.Select(map => $"{map} {MeleeMaps.NameOf(map)}")) + "; on each of the 13 the melee " +
            "field: bases, garrisons, structures, officers' names, Life and guards; Arena rules: mode 16, upgrades 3, " +
            $"{ArenaWireCodec.ArenaSeconds / 60} min, Arena Results).",
        ArenaMapsTestingRule.AllMaps =>
            "Arena maps: allMaps (17 Shui Xian Village, the 13 retail 4v4 Melee terrains and " +
            string.Join(", ", AllMapsArena.Where(map => map != ArenaWireCodec.ShuiXianVillage && !MeleeMaps.IsRetailTerrain(map))
                .Select(map => $"{map} {MeleeMaps.NameOf(map)}")) + $": {AllMapsArena.Length} maps, 20 Burning Fields left out; on " +
            "the 13 and on 3, 13, 14, 15 the melee field: bases, garrisons, structures, officers' names, Life and guards; on 16 and 18 " +
            "the Arena's own field as on 17: no base, neutral officers; Arena rules: mode 16, upgrades 3, " +
            $"{ArenaWireCodec.ArenaSeconds / 60} min, Arena Results).",
        _ => "Arena maps: shuiXian (map 17 only).",
    };

    /// <summary>The terrains of a rule in 1C02 order, Shui Xian Village first.</summary>
    public static IReadOnlyList<byte> ArenaMapsOf(ArenaMapsTestingRule rule) => rule switch
    {
        ArenaMapsTestingRule.Stronghold => StrongholdMaps,
        ArenaMapsTestingRule.BothStrongholds => BothStrongholdMaps,
        ArenaMapsTestingRule.RetailMelee => RetailMeleeMaps,
        ArenaMapsTestingRule.AllMaps => AllMapsArena,
        _ => ShuiXianMaps,
    };

    /// <summary>The terrains the Arena offers now.</summary>
    public static IReadOnlyList<byte> ArenaMapsOffered() => ArenaMapsOf(_arenaMaps);

    /// <summary>A rule that offers more than Shui Xian Village.</summary>
    private static bool ArenaMapsWide => _arenaMaps != ArenaMapsTestingRule.ShuiXian;

    /// <summary>The 21 times of 1C01: the Arena's for every offered map.</summary>
    internal static int[] ArenaMapsPreviewTimes()
    {
        var times = new int[ArenaWireCodec.PreviewDwordCount];
        foreach (var map in ArenaMapsOffered())
            if (ArenaWireCodec.ArenaTimeRule != ArenaTimeTestingRule.Retail) times[map] = ArenaWireCodec.ArenaRoomSeconds * ArenaWireCodec.PreviewUnitsPerSecond; else
            times[map] = ArenaWireCodec.ArenaSeconds * ArenaWireCodec.PreviewUnitsPerSecond;
        return times;
    }

    internal static ArenaWireCodec.BattlefieldRow ArenaMapsRow(byte force, ushort rooms, ushort players) =>
        ArenaWireCodec.ArenaRow(force, rooms, players) with { Maps = ArenaMapsOffered() };

    /// <summary>An Arena 0803 of the Arena's room mode on an offered map.</summary>
    internal static bool ArenaMapsAdmit(PvpKind kind, ArenaWireCodec.CreateSettings settings) =>
        kind.IsArena && settings.Mode == kind.RoomMode && ArenaMapsOffered().Contains(settings.Map);

    /// <summary>An Arena room on Stronghold or Stronghold 2 under a rule other than shuiXian: launched on the melee field.</summary>
    internal static bool StrongholdArenaField(PvpKind kind, byte map) =>
        _arenaMaps == ArenaMapsTestingRule.AllMaps ? kind.IsArena && AllMapsField(map) :
        _arenaMaps == ArenaMapsTestingRule.RetailMelee ? kind.IsArena && MeleeMaps.IsRetailTerrain(map) :
        kind.IsArena && ArenaMapsWide && map is StrongholdMap or StrongholdTwoMap;

    private static void ArenaMapsLog(GameSessionContext session, string reply) =>
        ConsoleLog.Info($"Game[{session.ConnectionId}] Arena maps offered: [{string.Join(", ", ArenaMapsOffered())}] ({reply}).");
}
