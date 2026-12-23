using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The door a player arrives through: the zone the player came from.</summary>
public enum ArrivalDoor { WestPlaza, CentralPlaza, EastPlaza, Market, Courtyard, Tavern, Quarters }

/// <summary>
/// Where a player appears on entering a plaza, Market, Courtyard or Tavern: in front of the door that leads back to the zone left, facing
/// into the scene.
/// </summary>
public static class CityArrivals
{
    public const byte GroundSnapHeight = 255;
    public const int OverrideReach = 150;

    public sealed record Arrival(int SceneKey, ArrivalDoor Door, short X, short Z, sbyte Heading);

    public static IReadOnlyList<Arrival> All { get; } =
    [
        new(0x00030102, ArrivalDoor.CentralPlaza, 2625, 2169, -90), // Wei West Plaza, door 6 (2625, 2229)
        new(0x00030102, ArrivalDoor.EastPlaza, 2981, 1845, 45), // Wei West Plaza, door 1 (3041, 1845)
        new(0x00030102, ArrivalDoor.Tavern, 1587, 2103, -90), // Wei West Plaza, door 2 (1587, 2163)
        new(0x00030102, ArrivalDoor.Quarters, 1525, 1137, 0), // Wei West Plaza, door 3 (1525, 1077)
        new(0x00030102, ArrivalDoor.Market, 1846, 2366, -90), // Wei West Plaza, door 4 (1846, 2426)
        new(0x00030102, ArrivalDoor.Courtyard, 3829, 1001, 45), // Wei West Plaza, door 5 (3889, 1001)
        new(0x00030103, ArrivalDoor.Courtyard, 2007, 382, 0), // Wei Central Plaza, door 0
        new(0x00030103, ArrivalDoor.WestPlaza, 1132, 1850, -45), // Wei Central Plaza, door 6 (1072, 1850)
        new(0x00030103, ArrivalDoor.Market, 1561, 2852, -45), // Wei Central Plaza, door 2 (1501, 2852)
        new(0x00030103, ArrivalDoor.Tavern, 1859, 3199, -45), // Wei Central Plaza, door 3 (1799, 3200)
        new(0x00030103, ArrivalDoor.Quarters, 2813, 2875, 45), // Wei Central Plaza, door 4 (2873, 2875)
        new(0x00030103, ArrivalDoor.EastPlaza, 2868, 1770, 45), // Wei Central Plaza, door 5 (2928, 1770)
        new(0x00030104, ArrivalDoor.CentralPlaza, 2089, 1993, -90), // Wei East Plaza, door 7 (2090, 2053)
        new(0x00030104, ArrivalDoor.WestPlaza, 1725, 1836, -68), // Wei East Plaza, door 9 (1683, 1879)
        new(0x00030104, ArrivalDoor.Courtyard, 541, 1228, -45), // Wei East Plaza, door 2 (481, 1228)
        new(0x00030104, ArrivalDoor.Market, 3185, 1488, 45), // Wei East Plaza, door 3 (3245, 1488)
        new(0x00030104, ArrivalDoor.Quarters, 1713, 1137, 0), // Wei East Plaza, door 4 (1713, 1077)
        new(0x00030104, ArrivalDoor.Tavern, 3142, 1653, -90), // Wei East Plaza, door 5 (3143, 1713)
        new(0x00030108, ArrivalDoor.CentralPlaza, 2254, 1553, 0), // Wei Market, door 0 (2254, 1493)
        new(0x00030108, ArrivalDoor.EastPlaza, 3148, 2709, 45), // Wei Market, door 1 (3208, 2709)
        new(0x00030108, ArrivalDoor.WestPlaza, 1305, 2497, -45), // Wei Market, door 2 (1245, 2497)
        new(0x00030109, ArrivalDoor.WestPlaza, 774, 1348, -90), // Wei Courtyard, door 0 (774, 1408)
        new(0x00030109, ArrivalDoor.CentralPlaza, 1000, 1348, -90), // Wei Courtyard, door 1 (1001, 1408)
        new(0x00030109, ArrivalDoor.EastPlaza, 1224, 1347, -90), // Wei Courtyard, door 2 (1224, 1407)
        new(0x00030105, ArrivalDoor.WestPlaza, 334, 566, -90), // Wei West Tavern, door 0 (334, 626)
        new(0x00030106, ArrivalDoor.CentralPlaza, 333, 566, -90), // Wei Central Tavern, door 0 (333, 626)
        new(0x00030107, ArrivalDoor.EastPlaza, 334, 566, -90), // Wei East Tavern, door 0 (335, 626)
        new(0x00030202, ArrivalDoor.EastPlaza, 3053, 2422, 45), // Wu West Plaza, door 7 (3113, 2422)
        new(0x00030202, ArrivalDoor.Tavern, 3064, 1003, 45), // Wu West Plaza, door 1 (3124, 1003)
        new(0x00030202, ArrivalDoor.Quarters, 1724, 1674, 0), // Wu West Plaza, door 2 (1724, 1614)
        new(0x00030202, ArrivalDoor.Market, 2929, 927, 0), // Wu West Plaza, door 3 (2929, 867)
        new(0x00030202, ArrivalDoor.Courtyard, 3971, 1647, 45), // Wu West Plaza, door 4 (4031, 1648)
        new(0x00030202, ArrivalDoor.CentralPlaza, 1728, 2893, -90), // Wu West Plaza, door 5 (1728, 2953)
        new(0x00030203, ArrivalDoor.Courtyard, 2854, 1041, 0), // Wu Central Plaza, door 0 (2854, 981)
        new(0x00030203, ArrivalDoor.WestPlaza, 2074, 2831, -45), // Wu Central Plaza, door 1
        new(0x00030203, ArrivalDoor.Market, 1939, 3753, -45), // Wu Central Plaza, door 2 (1879, 3753)
        new(0x00030203, ArrivalDoor.Tavern, 2293, 3806, -90), // Wu Central Plaza, door 3 (2293, 3866)
        new(0x00030203, ArrivalDoor.Quarters, 3414, 3773, 45), // Wu Central Plaza, door 4 (3474, 3773)
        new(0x00030203, ArrivalDoor.EastPlaza, 3998, 2808, 45), // Wu Central Plaza, door 9 (4058, 2808)
        new(0x00030204, ArrivalDoor.CentralPlaza, 1989, 2676, -90), // Wu East Plaza, door 8 (1990, 2736)
        new(0x00030204, ArrivalDoor.WestPlaza, 1470, 2534, -67), // Wu East Plaza, door 6 (1428, 2576)
        new(0x00030204, ArrivalDoor.Courtyard, 215, 1905, -45), // Wu East Plaza, door 2 (155, 1905)
        new(0x00030204, ArrivalDoor.Market, 2950, 2151, 45), // Wu East Plaza, door 3 (3010, 2151)
        new(0x00030204, ArrivalDoor.Quarters, 1474, 1648, 0), // Wu East Plaza, door 4 (1474, 1588)
        new(0x00030204, ArrivalDoor.Tavern, 2757, 1643, 45), // Wu East Plaza, door 5 (2817, 1643)
        new(0x00030208, ArrivalDoor.CentralPlaza, 2337, 1555, 0), // Wu Market, door 0 (2338, 1495)
        new(0x00030208, ArrivalDoor.EastPlaza, 3188, 2346, 45), // Wu Market, door 1 (3248, 2346)
        new(0x00030208, ArrivalDoor.WestPlaza, 1424, 2724, -45), // Wu Market, door 2 (1364, 2724)
        new(0x00030209, ArrivalDoor.CentralPlaza, 800, 1047, -90), // Wu Courtyard, door 0 (800, 1107)
        new(0x00030209, ArrivalDoor.EastPlaza, 1025, 1048, -90), // Wu Courtyard, door 1 (1025, 1108)
        new(0x00030209, ArrivalDoor.WestPlaza, 574, 1048, -90), // Wu Courtyard, door 18 (574, 1108)
        new(0x00030205, ArrivalDoor.WestPlaza, 335, 566, -90), // Wu West Tavern, door 0 (335, 626)
        new(0x00030206, ArrivalDoor.CentralPlaza, 334, 566, -90), // Wu Central Tavern, door 0 (334, 626)
        new(0x00030207, ArrivalDoor.EastPlaza, 334, 566, -90), // Wu East Tavern, door 0 (335, 626)
        new(0x00030302, ArrivalDoor.CentralPlaza, 2745, 2619, -90), // Shu West Plaza, door 8 (2745, 2679)
        new(0x00030302, ArrivalDoor.EastPlaza, 2971, 2272, 45), // Shu West Plaza, door 6 (3031, 2272)
        new(0x00030302, ArrivalDoor.Tavern, 2191, 2198, -90), // Shu West Plaza, door 2 (2191, 2258)
        new(0x00030302, ArrivalDoor.Quarters, 1521, 887, 0), // Shu West Plaza, door 3 (1521, 827)
        new(0x00030302, ArrivalDoor.Market, 1846, 2452, -90), // Shu West Plaza, door 4 (1845, 2512)
        new(0x00030302, ArrivalDoor.Courtyard, 3780, 1585, 45), // Shu West Plaza, door 5 (3840, 1585)
        new(0x00030303, ArrivalDoor.Courtyard, 1988, 345, 0), // Shu Central Plaza, door 0 (1988, 285)
        new(0x00030303, ArrivalDoor.WestPlaza, 1132, 1976, -45), // Shu Central Plaza, door 6 (1072, 1976)
        new(0x00030303, ArrivalDoor.Market, 1537, 2975, -45), // Shu Central Plaza, door 2 (1477, 2975)
        new(0x00030303, ArrivalDoor.Tavern, 1859, 3324, -45), // Shu Central Plaza, door 3 (1799, 3325)
        new(0x00030303, ArrivalDoor.Quarters, 2813, 2999, 45), // Shu Central Plaza, door 4 (2873, 2999)
        new(0x00030303, ArrivalDoor.EastPlaza, 2868, 1975, 45), // Shu Central Plaza, door 8 (2928, 1975)
        new(0x00030304, ArrivalDoor.CentralPlaza, 2045, 2148, -90), // Shu East Plaza, door 8 (2044, 2208)
        new(0x00030304, ArrivalDoor.WestPlaza, 1571, 1969, -67), // Shu East Plaza, door 6
        new(0x00030304, ArrivalDoor.Courtyard, 642, 1486, -45), // Shu East Plaza, door 2 (582, 1486)
        new(0x00030304, ArrivalDoor.Market, 2985, 998, 0), // Shu East Plaza, door 3 (2985, 938)
        new(0x00030304, ArrivalDoor.Quarters, 3365, 2134, -90), // Shu East Plaza, door 4 (3365, 2194)
        new(0x00030304, ArrivalDoor.Tavern, 2603, 1134, 0), // Shu East Plaza, door 5 (2603, 1074)
        new(0x00030308, ArrivalDoor.CentralPlaza, 2253, 1553, 0), // Shu Market, door 0 (2253, 1493)
        new(0x00030308, ArrivalDoor.EastPlaza, 3148, 2710, 45), // Shu Market, door 1 (3208, 2710)
        new(0x00030308, ArrivalDoor.WestPlaza, 1305, 2492, -45), // Shu Market, door 2 (1245, 2492)
        new(0x00030309, ArrivalDoor.WestPlaza, 707, 1451, -45), // Shu Courtyard, door 0 (647, 1451)
        new(0x00030309, ArrivalDoor.CentralPlaza, 877, 1597, -90), // Shu Courtyard, door 1 (877, 1657)
        new(0x00030309, ArrivalDoor.EastPlaza, 1050, 1448, 45), // Shu Courtyard, door 2 (1110, 1448)
        new(0x00030305, ArrivalDoor.WestPlaza, 333, 566, -90), // Shu West Tavern, door 0 (334, 626)
        new(0x00030306, ArrivalDoor.CentralPlaza, 332, 566, -90), // Shu Central Tavern, door 0 (333, 626)
        new(0x00030307, ArrivalDoor.EastPlaza, 333, 566, -90), // Shu East Tavern, door 0 (333, 626)
    ];

    public static bool TryGet(int sceneKey, ArrivalDoor door, out Arrival arrival)
    {
        arrival = All.FirstOrDefault(candidate => candidate.SceneKey == sceneKey && candidate.Door == door)!;
        return arrival is not null;
    }

    /// <summary>The door of the zone a scene id names, or null for House, Office and other scenes.</summary>
    public static ArrivalDoor? DoorFor(string sceneId)
    {
        ArgumentNullException.ThrowIfNull(sceneId);
        var zone = sceneId.StartsWith("wei-", StringComparison.Ordinal) || sceneId.StartsWith("shu-", StringComparison.Ordinal)
            ? sceneId[4..]
            : sceneId;
        return zone switch
        {
            "west-plaza" => ArrivalDoor.WestPlaza,
            "central-plaza" => ArrivalDoor.CentralPlaza,
            "east-plaza" => ArrivalDoor.EastPlaza,
            "market" => ArrivalDoor.Market,
            "courtyard" => ArrivalDoor.Courtyard,
            "west-tavern" or "central-tavern" or "east-tavern" => ArrivalDoor.Tavern,
            _ => null,
        };
    }

    public static SceneSpawn SpawnOf(Arrival arrival) =>
        new(arrival.X, arrival.Z, GroundSnapHeight, unchecked((byte)arrival.Heading));

    /// <summary>
    /// Post-processing of an accepted 0A10 (a door transition that staged another scene): the arrival in front of the door back to the
    /// scene left.
    /// </summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world)
    {
        if (request.Length != 10 || response.Frames.Count == 0 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.SceneInteraction ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || !world.TryGetScene(session.PendingSceneKey, out var destination) ||
            DoorFor(source.Id) is not { } door || !TryGet(destination.Key, door, out var arrival))
            return response;
        var target = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (world.TryGetRoute(source.Id, target, out var route) && route.SpawnOverride is { } measured && route.To == destination.Id)
        {
            if (Math.Sqrt(Math.Pow(measured.X - arrival.X, 2) + Math.Pow(measured.Z - arrival.Z, 2)) <= OverrideReach)
                return response;
            ConsoleLog.Info($"Game[{session.ConnectionId}] route arrival ({measured.X}, {measured.Z}) of {source.Id} is not at the {door} door of {destination.Id}.");
        }
        session.PendingSpawn = SpawnOf(arrival);
        ConsoleLog.Info($"Game[{session.ConnectionId}] arrival in {destination.Id} at the {door} door ({arrival.X}, {arrival.Z}).");
        return response;
    }
}
