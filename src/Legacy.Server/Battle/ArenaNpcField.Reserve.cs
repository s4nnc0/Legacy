using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopSpawnTestingRule _spawnRule = TroopSpawnTestingRule.Full;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseSpawnRule(TroopSpawnTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopSpawn must be full or reserve.");
        _spawnRule = rule;
    }

    public static TroopSpawnTestingRule SpawnRule => _spawnRule;

    /// <summary>The free roles kept for the areas of the players: three groups of five.</summary>
    public const int ReserveRoles = 15;

    /// <summary>Authored units from a player to the home of a group that may take the reserve (<see cref="AskRadius"/>).</summary>
    public const int AreaRadius = AskRadius;

    /// <summary>Authored units from every player to the nearest member of a group that gives its roles back for the reserve.</summary>
    public const int ReserveDistance = 60;

    private readonly TroopSpawnTestingRule _spawn = _spawnRule;

    private bool KeepsReserve => _spawn == TroopSpawnTestingRule.Reserve;

    /// <summary>The start line of the rule.</summary>
    public static string SpawnStartLine(TroopSpawnTestingRule rule, NpcStreamingTestingRule streaming) =>
        $"Troop spawn: {rule} (" + (rule == TroopSpawnTestingRule.Reserve
            ? $"the last {ReserveRoles} free NPC roles go only to the garrison a player stands in and to the groups within {AreaRadius} " +
              "of that player; another group that would take them is passed over in that step, with no eviction for it; at the end " +
              $"of each step the quiet groups {ReserveDistance} or more from every player give their roles back (retire: reserve), " +
              $"soldiers first, the farthest first, until {ReserveRoles} are free or in their quarantine, within the step's eviction " +
              $"limit; a waiting garrison evicts with the pin of {GarrisonPinRadius}, not {PinRadius}; the other pins, the evictions and " +
              "the quarantine unchanged"
            : "the shared NPC roles go to the waiting groups to the last one") +
        (rule != TroopSpawnTestingRule.Full && streaming == NpcStreamingTestingRule.Radius ? "; no effect: npcStreaming is radius" : "") + ").";

    /// <summary>A group of a player's list that would take a role of the reserve.</summary>
    private bool ReserveHolds(Group group, HashSet<Group> guards, (int X, int Z) player, DateTimeOffset now) =>
        FreeRoles(now) - group.Alive.Count(alive => alive) < ReserveRoles && !guards.Contains(group) &&
        DistanceTo(group, player) > AreaRadius;

    /// <summary>The end of a step under the reserve.</summary>
    private void RefillReserve(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players, bool[] occupied, List<ushort> retired, int budget)
    {
        if (ViewsOn) return;
        var need = ReserveRoles - FreeRoles(now) - PendingRoles(now);
        if (need <= 0 || budget <= 0)
            return;
        var spent = 0;
        foreach (var victim in _groups.Where(item => item.Active && !Pinned(item, now, players, occupied))
                     .Select(item => (Group: item, Distance: PlaceDistance(item, players)))
                     .Where(item => item.Distance >= ReserveDistance)
                     .OrderBy(item => item.Group.IsSoldier ? 0 : 1)
                     .ThenByDescending(item => item.Distance).ToList())
        {
            if (need <= 0 || spent >= budget)
                break;
            var count = victim.Group.Roles.Count(role => role != 0);
            RetireFor(victim.Group, now, retired, "reserve", players);
            need -= count;
            spent += count;
        }
    }
}
