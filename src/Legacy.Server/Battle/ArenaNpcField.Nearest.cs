using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static NpcStreamingTestingRule _streamingRule = NpcStreamingTestingRule.Radius;

    public static void UseStreamingRule(NpcStreamingTestingRule rule) => _streamingRule = rule;

    public static NpcStreamingTestingRule StreamingRule => _streamingRule;

    public const int PinRadius = 30;
    public const int BaseMargin = 5;
    public const int NearestRing = 20;
    public const int EvictionsPerStep = 15;
    private const int GarrisonLineLimit = 100;

    private readonly NpcStreamingTestingRule _streaming = _streamingRule;
    private int _garrisonLines;

    /// <summary>The base whose cell (with the margin) holds this place, or −1.</summary>
    private int BaseAt((int X, int Z) place)
    {
        for (var index = 0; index < _bases.Length; index++)
        {
            var definition = _bases[index].Definition;
            if (place.X >= definition.CellX * 50 - BaseMargin && place.X <= definition.CellX * 50 + 50 + BaseMargin &&
                place.Z >= definition.CellZ * 50 - BaseMargin && place.Z <= definition.CellZ * 50 + 50 + BaseMargin)
                return index;
        }
        return -1;
    }

    /// <summary>The distance from the group's nearest living member to its nearest player: reported places, else its home.</summary>
    private int PlaceDistance(Group group, IReadOnlyList<(int X, int Z)> players)
    {
        var best = -1;
        if (RoleDistance is { } distance)
            foreach (var role in group.Roles)
                if (role != 0 && distance(role) is >= 0 and var live && (best < 0 || live < best))
                    best = live;
        return best >= 0 ? best : players.Count == 0 ? int.MaxValue : Distance(group, players);
    }

    private bool Pinned(Group group, DateTimeOffset now, IReadOnlyList<(int X, int Z)> players, bool[] occupied) =>
        Pinned(group, now, players, occupied, PinRadiusFor(_streaming));

    private bool Pinned(Group group, DateTimeOffset now, IReadOnlyList<(int X, int Z)> players, bool[] occupied, int pinRadius)
    {
        if (Fresh(group, now))
            return true;
        if (now - group.LastFight < EngagementHold)
            return true;
        if (group.Source.Base >= 0 && group.Source.Base < occupied.Length && occupied[group.Source.Base] &&
            _bases[group.Source.Base].Garrison.Contains(group))
            return true;
        if (RoleDistance is { } distance)
            foreach (var role in group.Roles)
                if (role != 0 && distance(role) is >= 0 and var live && live <= pinRadius)
                    return true;
        return false;
    }

    /// <summary>Roles that come free after their quarantine (not the reserved ones).</summary>
    private int PendingRoles(DateTimeOffset now)
    {
        var pending = 0;
        foreach (var role in _pool)
            if (_roleGroup[role] is null && _roleFreeAt[role] > now && _roleFreeAt[role] != DateTimeOffset.MaxValue)
                pending++;
        return pending;
    }

    private int AvailableRoles()
    {
        var available = 0;
        foreach (var role in _pool)
            if (_roleFreeAt[role] != DateTimeOffset.MaxValue)
                available++;
        return available;
    }

    private void StreamNearest(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players, List<ushort> retired, List<ArenaNpcGroup> spawned)
    {
        var occupied = new bool[_bases.Length];
        var standing = new int[players.Count];
        var teams = GarrisonFirst ? TeamsOf(players.Count) : [];
        for (var index = 0; index < players.Count; index++)
        {
            if (BaseAt(players[index]) is >= 0 and var inside)
                occupied[inside] = true;
            if ((standing[index] = GarrisonFirst ? BaseNear(players[index], teams[index]) : BaseAt(players[index])) >= 0)
                occupied[standing[index]] = true;
        }

        if (ShareRuleOn) ShareBegin(now, players);
        foreach (var group in _groups.Where(group => group.Active))
        {
            if (PlaceDistance(group, players) <= (group.IsSoldier ? SoldierRetirementRadius : RetirementRadius) ||
                Pinned(group, now, players, occupied))
                continue;
            RetireFor(group, now, retired, "distance", players);
        }

        var wanted = new List<Queue<Group>>(players.Count);
        var guards = new List<HashSet<Group>>(players.Count);
        for (var index = 0; index < players.Count; index++)
        {
            var player = players[index];
            var garrison = standing[index] >= 0
                ? _bases[standing[index]].Garrison.Where(group => !group.Active && !group.Defeated && !group.LeaderDown)
                    .OrderBy(group => IsKey(group.Source.Role) ? 0 : 1).ThenBy(group => DistanceTo(group, player)).ToList()
                : [];
            if (GarrisonFirst)
                garrison = Crowded(garrison, players.Count);
            if (GarrisonSummary) NoteGarrison(index, players.Count, standing[index], garrison, now);
            if (garrison.Count > 0 && _garrisonLines++ < GarrisonLineLimit)
                Log?.Invoke($"garrison: player {index} in base {standing[index]} (kind {_bases[standing[index]].Definition.Kind}), " +
                    $"{garrison.Count} group(s) of its garrison wait");
            var near = _groups
                .Where(group => !group.Active && !group.Defeated && !group.LeaderDown && !garrison.Contains(group) &&
                    DistanceTo(group, player) <= (group.IsSoldier ? SoldierActivationRadius : ActivationRadius))
                .OrderBy(group => DistanceTo(group, player) / NearestRing).ThenBy(group => group.Priority)
                .ThenBy(group => DistanceTo(group, player));
            wanted.Add(new Queue<Group>(garrison.Concat(near)));
            if (_shareOn) wanted[^1] = ShareQueue(wanted[^1], garrison, index);
            guards.Add(garrison.ToHashSet());
            if (ReturnsFirst) wanted[^1] = ReturnsFirstQueue(wanted[^1], guards[^1], player, index, players.Count);
        }

        var share = AvailableRoles() / Math.Max(1, players.Count);
        var used = Used(players);
        var order = Enumerable.Range(0, players.Count)
            .OrderBy(index => GarrisonFirst && wanted[index].Count > 0 && guards[index].Contains(wanted[index].Peek()) ? 0 : 1)
            .ThenBy(index => used[index]).ToArray();
        if (ReturnsFirst) order = ReturnFirstOrder(order, wanted, guards);
        var evictionLimit = GarrisonFirst ? GarrisonEvictionsPerStep : EvictionsPerStep;
        var taken = new HashSet<Group>();
        var blocked = new bool[players.Count];
        var evicted = 0;
        for (var progress = true; progress;)
        {
            progress = false;
            foreach (var index in order)
            {
                var queue = wanted[index];
                while (queue.Count > 0 && taken.Contains(queue.Peek()))
                    queue.Dequeue();
                if (blocked[index] || queue.Count == 0)
                    continue;
                var group = queue.Peek();
                if (KeepsReserve && ReserveHolds(group, guards[index], players[index], now)) { queue.Dequeue(); progress = true; continue; }
                if (ShareCapped(group)) { blocked[index] = true; continue; }
                if (TryActivate(group, now, spawned))
                {
                    if (_shareOn) ShareCounted(group);
                    NoteActivated(group, now);
                    queue.Dequeue();
                    taken.Add(group);
                    used[index] += group.Roles.Count(role => role != 0);
                    progress = true;
                    continue;
                }
                blocked[index] = true;
                // A waiting garrison asks for all its members at once, so it comes in one or two steps, not a group a second.
                var asked = guards[index].Contains(group)
                    ? queue.Where(guards[index].Contains).Sum(item => item.Alive.Count(alive => alive))
                    : group.Alive.Count(alive => alive);
                if (ReturnsFirst && IsReturnHead(index, group)) asked = ReturnsAsked(index, queue);
                var need = asked - FreeRoles(now) - PendingRoles(now);
                if (_shareOn && AsksAhead && !guards[index].Contains(group)) need = ShareAsked(asked, queue, taken, index, players[index]) - FreeRoles(now) - PendingFor(now, index); else
                if (AsksAhead)
                    need = AskedAhead(asked, group, queue, taken, guards[index], players[index]) - FreeRoles(now) - PendingFor(now, index);
                if (_shareOn && !AsksAhead && !guards[index].Contains(group)) need = ShareLeadAsked(asked, queue, taken, index) - FreeRoles(now) - PendingRoles(now);
                var reach = DistanceTo(group, players[index]) + NearestRing;
                var forGarrison = GarrisonFirst && guards[index].Contains(group);
                var pinRadius = forGarrison ? PinRadius : PinRadiusFor(_streaming);
                if (KeepsReserve && forGarrison) pinRadius = PinRadiusFor(_streaming);
                if (_shareOn && (need <= 0 || evicted >= evictionLimit)) continue;
                foreach (var victim in _groups.Where(item => item.Active && !taken.Contains(item) && !Pinned(item, now, players, occupied, pinRadius))
                             .Select(item => (Group: item, Distance: PlaceDistance(item, players)))
                             .Where(item => item.Distance > reach)
                             .OrderBy(item => GarrisonFirst && item.Group.IsSoldier ? 0 : 1)
                             .ThenByDescending(item => item.Distance).ToList())
                {
                    if (need <= 0 || evicted >= evictionLimit)
                        break;
                    if (_shareOn && LeadPinned(victim.Group)) continue;
                    if (_shareOn && !guards[index].Contains(group) && !(ReturnsFirst && IsReturnHead(index, group)) && ShareRanksFirst(victim.Group, group, index, players[index])) continue;
                    var owner = OwnerOf(victim.Group, players);
                    var count = victim.Group.Roles.Count(role => role != 0);
                    if (owner != index && (forGarrison ? used[owner] - count < GarrisonFloor : used[owner] <= share))
                        continue;
                    if (_ask != NpcAskTestingRule.Head)
                        MarkFor(victim.Group, index, owner, victim.Distance, now);
                    RetireFor(victim.Group, now, retired, $"nearest (for player {index})", players);
                    used[owner] -= count;
                    need -= count;
                    evicted += count;
                }
            }
        }
        if (KeepsReserve) RefillReserve(now, players, occupied, retired, Math.Max(0, evictionLimit - evicted));
        if (_ask != NpcAskTestingRule.Head)
            View(now, players);
    }
}
