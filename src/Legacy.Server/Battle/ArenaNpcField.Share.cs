using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopShareTestingRule _shareRule = TroopShareTestingRule.Off;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseShareRule(TroopShareTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopShare must be off or smart.");
        _shareRule = rule;
    }

    public static TroopShareTestingRule ShareRule => _shareRule;

    /// <summary>How far ahead a running player is ranked from.</summary>
    public static readonly TimeSpan ShareLeadTime = TimeSpan.FromSeconds(3);

    /// <summary>The farthest lead point, in authored units from the player.</summary>
    public const int ShareLeadLimit = 25;

    /// <summary>The slowest and the fastest move (authored units a second) that gives a lead point.</summary>
    public const double ShareSpeedLow = 2;

    public const double ShareSpeedHigh = 10;

    /// <summary>The longest time between two steps whose places give a speed.</summary>
    public static readonly TimeSpan ShareSpeedWindow = TimeSpan.FromSeconds(2.5);

    /// <summary>The most roles and groups that come in one step after the population.</summary>
    public const int ShareCapRoles = 25;

    public const int ShareCapGroups = 5;

    /// <summary>The players whose places the lead keeps (a match has at most 8).</summary>
    private const int SharePlayers = 16;

    private readonly TroopShareTestingRule _share = _shareRule;
    private readonly (int X, int Z)[] _sharePrevious = new (int X, int Z)[SharePlayers];
    private readonly DateTimeOffset[] _sharePreviousAt = new DateTimeOffset[SharePlayers];
    private readonly (int X, int Z)[] _shareLead = new (int X, int Z)[SharePlayers];
    private readonly bool[] _shareMoving = new bool[SharePlayers];
    private int[] _shareTeams = [];
    private bool _shareOn;
    private int _shareSteps;
    private int _shareRoles;
    private int _shareGroups;
    private int _sharePlayers;

    /// <summary>The match is an Arena match (mode 16): the rule leaves its field.</summary>
    public bool ShareArena { get; set; }

    /// <summary>
    /// The participant (the match's index, below 8) of each place given to <see cref="Stream"/>, in the order of the places.
    /// </summary>
    public Func<IReadOnlyList<int>>? SharePlayerIds { get; set; }

    private bool ShareRuleOn => _share == TroopShareTestingRule.Smart;

    /// <summary>The start line of the rule.</summary>
    public static string ShareStartLine(TroopShareTestingRule rule, NpcStreamingTestingRule streaming) =>
        $"Troop share: {rule} (" + (rule == TroopShareTestingRule.Smart
            ? "with 2+ players, Arena excluded: after its garrison a player's list has the groups not of its team before its own, and an " +
              "eviction for its first waiting group never takes a group its list ranks before that one; " +
              $"a player running {ShareSpeedLow:0}..{ShareSpeedHigh:0} units a second is ranked from its place {ShareLeadTime.TotalSeconds:0} s " +
              $"ahead (at most {ShareLeadLimit} units), asks for its groups within {AskRadius} of that point too (under head asking those " +
              "not of its team), and " +
              $"no group within {GarrisonPinRadius} of that point is evicted; after the population at most {ShareCapRoles} roles and " +
              $"{ShareCapGroups} groups come in one step; one player and the Arena unchanged"
            : "each player's nearest groups take the shared NPC roles") +
        (rule != TroopShareTestingRule.Off && streaming == NpcStreamingTestingRule.Radius ? "; no effect: npcStreaming is radius" : "") + ").";

    /// <summary>The start of a step under the rule: whether it acts, the lead points, the players' teams, the cap's count.</summary>
    private void ShareBegin(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players)
    {
        _shareSteps++;
        _shareRoles = 0;
        _shareGroups = 0;
        _shareOn = players.Count >= 2 && !ShareArena;
        _sharePlayers = Math.Min(players.Count, SharePlayers);
        var ids = SharePlayerIds?.Invoke();
        var byId = ids is not null && ids.Count == players.Count;
        for (var index = 0; index < _sharePlayers; index++)
        {
            var place = players[index];
            var key = byId ? ids![index] : index;
            _shareLead[index] = place;
            _shareMoving[index] = false;
            var since = now - _sharePreviousAt[key];
            if (_sharePreviousAt[key] != default && since > TimeSpan.Zero && since <= ShareSpeedWindow)
            {
                var seconds = since.TotalSeconds;
                var vx = (place.X - _sharePrevious[key].X) / seconds;
                var vz = (place.Z - _sharePrevious[key].Z) / seconds;
                var speed = Math.Sqrt(vx * vx + vz * vz);
                if (speed is >= ShareSpeedLow and <= ShareSpeedHigh)
                {
                    var ahead = Math.Min(ShareLeadLimit, speed * ShareLeadTime.TotalSeconds);
                    _shareLead[index] = ((int)Math.Round(place.X + vx / speed * ahead), (int)Math.Round(place.Z + vz / speed * ahead));
                    _shareMoving[index] = true;
                }
            }
            _sharePrevious[key] = place;
            _sharePreviousAt[key] = now;
        }
        _shareTeams = _shareOn ? [.. TeamsOf(players.Count)] : [];
    }

    /// <summary>A player's list under the rule.</summary>
    private Queue<Group> ShareQueue(Queue<Group> wanted, ICollection<Group> garrison, int index)
    {
        var moving = index < _sharePlayers && _shareMoving[index];
        var team = index < _shareTeams.Length ? _shareTeams[index] : -1;
        var result = new Queue<Group>(wanted.Count);
        var rest = new List<Group>(wanted.Count);
        bool Own(Group group) => team is 0 or 1 && group.Source.Team == team;
        foreach (var group in wanted)
            if (garrison.Contains(group)) result.Enqueue(group); else rest.Add(group);
        if (!moving)
        {
            foreach (var group in rest)
                if (!Own(group))
                    result.Enqueue(group);
            foreach (var group in rest)
                if (Own(group))
                    result.Enqueue(group);
            return result;
        }
        var from = _shareLead[index];
        var groups = rest.ToArray();
        var keys = new long[groups.Length];
        for (var at = 0; at < groups.Length; at++)
            keys[at] = ShareKey(Own(groups[at]), DistanceTo(groups[at], from), groups[at].Priority, at);
        Array.Sort(keys, groups);
        foreach (var group in groups)
            result.Enqueue(group);
        return result;
    }

    /// <summary>A group's rank in a running player's list as one number.</summary>
    private static long ShareKey(bool own, int distance, int priority, int order) =>
        (own ? 1L << 62 : 0L) | (long)(distance / NearestRing) << 35 | (long)priority << 33 | (long)(distance % NearestRing) << 28 | (uint)order;

    private bool ShareRanksFirst(Group victim, Group head, int index, (int X, int Z) player)
    {
        var team = index < _shareTeams.Length ? _shareTeams[index] : -1;
        var from = index < _sharePlayers && _shareMoving[index] ? _shareLead[index] : player;
        bool Own(Group group) => team is 0 or 1 && group.Source.Team == team;
        return ShareKey(Own(victim), DistanceTo(victim, from), victim.Priority, 0) < ShareKey(Own(head), DistanceTo(head, from), head.Priority, 0);
    }

    /// <summary>The step's cap is reached for this group (never in the first step, never for the step's first group).</summary>
    private bool ShareCapped(Group group) =>
        _shareOn && _shareSteps > 1 && _shareGroups > 0 &&
        (_shareGroups >= ShareCapGroups || _shareRoles + group.Alive.Count(alive => alive) > ShareCapRoles);

    /// <summary>A group came in this step: its roles and itself count toward the cap.</summary>
    private void ShareCounted(Group group)
    {
        _shareRoles += group.Roles.Count(role => role != 0);
        _shareGroups++;
    }

    /// <summary>A group whose home lies within <see cref="GarrisonPinRadius"/> of the lead point of a running player.</summary>
    private bool LeadPinned(Group group)
    {
        for (var index = 0; index < _sharePlayers; index++)
            if (_shareMoving[index] && DistanceTo(group, _shareLead[index]) <= GarrisonPinRadius)
                return true;
        return false;
    }

    /// <summary>What a blocked player asks for under ahead asking and the rule.</summary>
    private int ShareAsked(int asked, IEnumerable<Group> queue, HashSet<Group> taken, int index, (int X, int Z) player)
    {
        var moving = index < _sharePlayers && _shareMoving[index];
        var lead = moving ? _shareLead[index] : player;
        var ahead = 0;
        foreach (var item in queue)
            if (!item.Active && !taken.Contains(item) && (DistanceTo(item, player) <= AskRadius || moving && DistanceTo(item, lead) <= AskRadius))
                ahead += item.Alive.Count(alive => alive);
        return Math.Max(asked, ahead);
    }

    /// <summary>What a blocked player asks for under head asking and the rule.</summary>
    private int ShareLeadAsked(int asked, IEnumerable<Group> queue, HashSet<Group> taken, int index)
    {
        if (index >= _sharePlayers || !_shareMoving[index])
            return asked;
        var team = index < _shareTeams.Length ? _shareTeams[index] : -1;
        var ahead = 0;
        foreach (var item in queue)
            if (!item.Active && !taken.Contains(item) && !(team is 0 or 1 && item.Source.Team == team) &&
                DistanceTo(item, _shareLead[index]) <= AskRadius)
                ahead += item.Alive.Count(alive => alive);
        return Math.Max(asked, ahead);
    }
}
