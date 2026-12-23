using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static NpcAskTestingRule _askRule = NpcAskTestingRule.Head;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseAskRule(NpcAskTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.npcAsk must be head, headView or ahead.");
        _askRule = rule;
    }

    public static NpcAskTestingRule AskRule => _askRule;

    public const int AskRadius = 30;

    public static readonly TimeSpan ViewInterval = TimeSpan.FromSeconds(10);
    public const int ViewLinesPerPlayer = 70;
    private const int ViewPlayers = 16;

    private readonly NpcAskTestingRule _ask = _askRule;

    /// <summary>
    /// The player (index + 1) a role in its quarantine was evicted for, valid while <see cref="_askedUntil"/> is its free time.
    /// </summary>
    private readonly int[] _askedFor = new int[NpcIds.Capacity];
    private readonly DateTimeOffset[] _askedUntil = new DateTimeOffset[NpcIds.Capacity];

    private readonly (int X, int Z)[] _viewPlace = new (int X, int Z)[ViewPlayers];
    private readonly DateTimeOffset[] _viewPlaceAt = new DateTimeOffset[ViewPlayers];
    private readonly DateTimeOffset[] _viewAt = new DateTimeOffset[ViewPlayers];
    private readonly int[] _viewLines = new int[ViewPlayers];
    private readonly int[] _viewEvicted = new int[ViewPlayers];
    private readonly int[] _viewNear30 = new int[ViewPlayers];
    private readonly int[] _viewNear45 = new int[ViewPlayers];
    private readonly int[] _viewNear60 = new int[ViewPlayers];

    private bool AsksAhead => _ask == NpcAskTestingRule.Ahead;

    /// <summary>The start line of the rule.</summary>
    public static string AskStartLine(NpcAskTestingRule rule, NpcStreamingTestingRule streaming) =>
        $"NPC ask: {rule} (" + rule switch
        {
            NpcAskTestingRule.Ahead =>
                $"a blocked player asks room for every group of its wanted list within {AskRadius} of its place, at least the first; " +
                "a role evicted for a player counts against that player's need only while its quarantine lasts, the garrison's need too " +
                "(a role freed by a fall, a distance retirement or a return counts for every player); at most " +
                $"{GarrisonEvictionsPerStep} roles a step under garrison ({EvictionsPerStep} under nearest), the share, the floor of " +
                $"{GarrisonFloor}, the pins and the {RoleQuarantineOf(_roleQuarantineRule).TotalSeconds:0} s quarantine unchanged; {ViewLine}",
            NpcAskTestingRule.HeadView =>
                $"a blocked player asks room for its first waiting group, every role in its quarantine counts for every player; {ViewLine}",
            _ => "a blocked player asks room for its first waiting group (a garrison for all its waiting members), every role in its " +
                 "quarantine counts for every player",
        } + (rule != NpcAskTestingRule.Head && streaming == NpcStreamingTestingRule.Radius ? "; no effect: npcStreaming is radius" : "") + ").";

    private static string ViewLine =>
        $"one view: line a player every {ViewInterval.TotalSeconds:0} s, at most {ViewLinesPerPlayer} a match";

    /// <summary>What a blocked player asks for under ahead.</summary>
    private int AskedAhead(int asked, Group head, IEnumerable<Group> queue, HashSet<Group> taken, HashSet<Group> guards, (int X, int Z) player)
    {
        if (guards.Contains(head))
            return asked;
        var ahead = 0;
        foreach (var item in queue)
            if (!item.Active && !taken.Contains(item) && DistanceTo(item, player) <= AskRadius)
                ahead += item.Alive.Count(alive => alive);
        return Math.Max(asked, ahead);
    }

    /// <summary>The roles in their quarantine that count against a player's need: its own marks and the unmarked ones.</summary>
    internal int PendingFor(DateTimeOffset now, int index)
    {
        var pending = 0;
        foreach (var role in _pool)
            if (_roleGroup[role] is null && _roleFreeAt[role] > now && _roleFreeAt[role] != DateTimeOffset.MaxValue &&
                (_askedFor[role] == 0 || _askedUntil[role] != _roleFreeAt[role] || _askedFor[role] == index + 1))
                pending++;
        return pending;
    }

    /// <summary>Before a group is evicted for player <paramref name="index"/>.</summary>
    private void MarkFor(Group victim, int index, int owner, int distance, DateTimeOffset now)
    {
        var until = now + _roleQuarantine;
        var roles = 0;
        foreach (var role in victim.Roles)
            if (role != 0)
            {
                _askedFor[role] = index + 1;
                _askedUntil[role] = until;
                roles++;
            }
        if (index < ViewPlayers)
            _viewEvicted[index] += roles;
        if (owner >= 0 && owner < ViewPlayers && distance < 60)
        {
            _viewNear60[owner]++;
            if (distance < 45)
                _viewNear45[owner]++;
            if (distance < 30)
                _viewNear30[owner]++;
        }
    }

    private void View(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players)
    {
        if (_ask == NpcAskTestingRule.Head || Log is not { } log)
            return;
        int[]? used = null;
        for (var index = 0; index < players.Count && index < ViewPlayers; index++)
        {
            var place = players[index];
            var speed = 0.0;
            if (_viewPlaceAt[index] != default && now > _viewPlaceAt[index])
            {
                var dx = (double)place.X - _viewPlace[index].X;
                var dz = (double)place.Z - _viewPlace[index].Z;
                speed = Math.Sqrt(dx * dx + dz * dz) / (now - _viewPlaceAt[index]).TotalSeconds;
            }
            _viewPlace[index] = place;
            _viewPlaceAt[index] = now;
            if (_viewAt[index] == default)
            {
                _viewAt[index] = now;
                continue;
            }
            if (now - _viewAt[index] < ViewInterval || _viewLines[index] >= ViewLinesPerPlayer)
                continue;
            var present = 0;
            var waiting = 0;
            foreach (var group in _groups)
            {
                if (DistanceTo(group, place) > AskRadius)
                    continue;
                if (group.Active)
                    present++;
                else if (!group.Defeated && !group.LeaderDown)
                    waiting++;
            }
            used ??= Used(players);
            log($"view: player {index} at {place.X}/{place.Z} moving {speed:0.0} u/s; groups within {AskRadius}: present {present}, " +
                $"waiting {waiting}; roles held {used[index]}; last {(now - _viewAt[index]).TotalSeconds:0} s: {_viewEvicted[index]} role(s) " +
                $"evicted for it, event 33 beside it {_viewNear60[index]} group(s) under 60 ({_viewNear45[index]} under 45, " +
                $"{_viewNear30[index]} under 30)");
            _viewAt[index] = now;
            _viewLines[index]++;
            _viewEvicted[index] = _viewNear30[index] = _viewNear45[index] = _viewNear60[index] = 0;
        }
    }
}
