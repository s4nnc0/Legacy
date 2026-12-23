using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopSurvivorTestingRule _survivorRule = TroopSurvivorTestingRule.Retire;
    private static NpcRetireTestingRule _retireRule = NpcRetireTestingRule.Home;

    /// <summary>The rules of every field created afterwards (set once at start).</summary>
    public static void UseSurvivorRule(TroopSurvivorTestingRule rule) => _survivorRule = rule;

    public static void UseRetireRule(NpcRetireTestingRule rule) => _retireRule = rule;

    public static TroopSurvivorTestingRule SurvivorRule => _survivorRule;

    public static NpcRetireTestingRule RetireRule => _retireRule;

    /// <summary>How long a kept formation waits after its last survivor fell or left.</summary>
    public static readonly TimeSpan SurvivorGrace = TimeSpan.FromSeconds(5);

    private const int RetireLineLimit = 150;

    /// <summary>The client's objects 0..0x2FF.</summary>
    private const int ObjectLimit = 0x300;

    private readonly TroopSurvivorTestingRule _survivors = _survivorRule;
    private readonly NpcRetireTestingRule _retire = _retireRule;
    private readonly int[] _fallenObject = new int[NpcIds.Capacity];
    private readonly bool[] _holdLogged = new bool[ObjectLimit];
    private int _retireLines;

    /// <summary>
    /// The distance of a role's member to the nearest player, as the owner's client last reported its place (−1 when no place is known).
    /// </summary>
    public Func<ushort, int>? RoleDistance { get; set; }

    /// <summary>A kept formation waits while a survivor holds a role, and <see cref="SurvivorGrace"/> after the last one.</summary>
    private bool HoldsReturn(Group group, DateTimeOffset now)
    {
        if (_survivors == TroopSurvivorTestingRule.Retire)
            return false;
        var standing = 0;
        for (var member = 0; member < group.Roles.Length; member++)
            if (group.Alive[member] && group.Roles[member] != 0)
                standing++;
        var hold = standing > 0 || now - group.LastFight < SurvivorGrace;
        if (NearHold) hold = HoldsNear(group, now);
        var slot = group.Source.ObjectId < _holdLogged.Length ? group.Source.ObjectId : 0;
        if (hold && standing > 0 && !_holdLogged[slot])
        {
            _holdLogged[slot] = true;
            Log?.Invoke($"troop return held: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}, " +
                $"{standing} survivor(s) standing (keep)");
        }
        if (!hold)
            _holdLogged[slot] = false;
        return hold;
    }

    /// <summary>Before a kept formation comes back: event 33 for its fallen roles no group took again.</summary>
    private void RetireStale(Group group, List<ushort> retired)
    {
        if (ViewsOn) NoteViewReturn(group, _lastStream);
        if (_survivors == TroopSurvivorTestingRule.Retire)
            return;
        if (ViewsOn) { RetireStaleWorld(group, retired); return; }
        foreach (var role in NpcIds.Pool)
            if (_fallenObject[role] == group.Source.ObjectId + 1 && _roleGroup[role] is null && !retired.Contains((ushort)role))
            {
                retired.Add((ushort)role);
                _fallenObject[role] = 0;
            }
    }

    private void NoteFallen(ushort role, Group group) => _fallenObject[role] = group.Source.ObjectId + 1;

    private void ClearFallen(ushort role) => _fallenObject[role] = 0;

    /// <summary>
    /// Under <see cref="NpcRetireTestingRule.Seen"/>: a living member stands within the group's retirement radius of a player.
    /// </summary>
    private bool KeepsSeenGroup(Group group)
    {
        if (_retire != NpcRetireTestingRule.Seen || RoleDistance is not { } distance)
            return false;
        var radius = group.IsSoldier ? SoldierRetirementRadius : RetirementRadius;
        foreach (var role in group.Roles)
            if (role != 0 && distance(role) is >= 0 and var live && live <= radius)
                return true;
        return false;
    }

    /// <summary>A retirement with its reason in the log.</summary>
    private void RetireFor(Group group, DateTimeOffset now, List<ushort> retired, string reason, IReadOnlyList<(int X, int Z)> players)
    {
        if (_retireLines < RetireLineLimit && Log is { } log)
        {
            _retireLines++;
            var roles = group.Roles.Count(role => role != 0);
            var nearest = -1;
            if (RoleDistance is { } distance)
                foreach (var role in group.Roles)
                    if (role != 0 && distance(role) is >= 0 and var live && (nearest < 0 || live < nearest))
                        nearest = live;
            log($"retire: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team} {reason}, " +
                $"{roles} role(s), home {(players.Count == 0 ? -1 : Distance(group, players))} from the nearest player, " +
                $"nearest member {(nearest < 0 ? "unknown" : nearest.ToString())}");
        }
        if (MapShared) NoteMapWithdrawn(group);
        RetireGroup(group, now, retired);
    }
}
