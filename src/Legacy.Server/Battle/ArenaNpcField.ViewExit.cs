namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>[client] The smallest far plane of the client, in authored units.</summary>
    public const int ExitFarDistance = 85;

    /// <summary>The second tier of a ranked want's exits.</summary>
    public const int ExitMidDistance = 55;

    /// <summary>No exit below this distance but for a group the seat must take (the garrison's pin).</summary>
    public const int ExitNeverBelow = GarrisonPinRadius;

    /// <summary>The roles a step may take out for a ranked want (nearest streaming's eviction limit).</summary>
    public const int ExitRankedRoles = EvictionsPerStep;

    /// <summary>The roles a step may take out for a group the seat must take (garrison streaming's eviction limit).</summary>
    public const int ExitMandatoryRoles = GarrisonEvictionsPerStep;

    /// <summary>No wanted group (a layout object the client never names: 10 bits, at most 0x2FF).</summary>
    public const ushort NoViewObject = 0xFFFF;

    /// <summary>The exits a seat's view had, by tier (far, mid, near45, inner, fresh), since the field was built.</summary>
    private readonly int[] _seatExits = new int[ArenaBattleCodec.RoleCount * 5];

    /// <summary>Each layout object's place in the field's group list, plus 1 (0: not looked up yet).</summary>
    private readonly int[] _exitIndex = new int[ObjectLimit];

    /// <summary>The seat's held groups for one choice (the view manager's answer), reused.</summary>
    private readonly List<(ushort ObjectId, DateTimeOffset Entered)> _exitHeld = [];

    /// <summary>The seat's candidates for one choice, reused.</summary>
    private readonly List<ExitCandidate> _exitCandidates = [];

    /// <summary>Which candidates one pass of the exits has taken (one per candidate), reused.</summary>
    private bool[] _exitTaken = [];

    /// <summary>The tier of an exit at <paramref name="distance"/> authored units.</summary>
    public static ExitTier ExitTierOf(int distance) =>
        distance >= ExitFarDistance ? ExitTier.Far : distance >= ExitMidDistance ? ExitTier.Mid : distance >= ExitNeverBelow ? ExitTier.Near45 : ExitTier.Inner;

    /// <summary>
    /// A seat's view as its exits and returns weigh it: its player's place and the point it ranks from, its team, its free roles, whether
    /// this is its first step.
    /// </summary>
    internal readonly record struct ViewSeatState(bool Known, (int X, int Z) Place, (int X, int Z) From, int Team, int Free, bool First);

    /// <summary>One held group as the exits weigh it.</summary>
    internal readonly record struct ExitCandidate(ushort ObjectId, int Distance, DateTimeOffset Entered, bool Given, bool RankedBefore,
        int Members, bool Soldier);

    /// <summary>
    /// The seat's player, its point, team and free roles (the view manager answers; nothing under a phase without views).
    /// </summary>
    partial void ViewSeatOf(int seat, DateTimeOffset now, ref ViewSeatState state);

    /// <summary>The groups the seat's view holds: layout object and the time it entered.</summary>
    partial void ViewHeldOf(int seat, DateTimeOffset now, List<(ushort ObjectId, DateTimeOffset Entered)> held);

    /// <summary>Whether the seat must keep a group its view holds now: one of its mandatory classes.</summary>
    partial void ViewKeepsOf(int seat, ushort objectId, DateTimeOffset now, ref bool keep);

    partial void ViewWantedOf(int seat, DateTimeOffset now, bool mandatory, ref ushort objectId);

    /// <summary>
    /// The distance from the seat's player to the nearest living member of the id's group (the match's <c>RoleDistanceToSeat</c>), or −1.
    /// </summary>
    partial void ViewDistanceOf(ushort id, int seat, ref int distance);

    internal Func<int, DateTimeOffset, ViewSeatState>? ViewSeatHook { get; set; }

    internal Func<int, DateTimeOffset, IReadOnlyList<(ushort ObjectId, DateTimeOffset Entered, bool Mandatory)>>? ViewHeldHook { get; set; }

    internal Func<int, bool, ushort>? ViewWantedHook { get; set; }

    internal Func<ushort, int, int>? ViewDistanceHook { get; set; }

    internal int ExitKeepsAskedHook { get; private set; }

    partial void ChooseExits(int seat, int wanted, bool mandatory, int free, DateTimeOffset now, List<(ushort Id, ExitTier Tier)> exits)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount || wanted <= 0 || SeatOfView(seat, now) is not { Known: true } state)
            return;
        var wantedObject = NoViewObject;
        if (!mandatory)
        {
            if (ViewWantedHook is { } wantedHook)
                wantedObject = wantedHook(seat, mandatory);
            else
                ViewWantedOf(seat, now, mandatory, ref wantedObject);
        }
        var candidates = ExitCandidates(seat, state, wantedObject == NoViewObject ? null : ExitGroupOf(wantedObject), now);
        var first = exits.Count;
        if (free >= wanted)
        {
            var reserve = ReserveOf(seat);
            if (!mandatory && reserve > 0 && free - reserve < wanted)
                ReserveExits(seat, candidates, wanted + ReserveRoles - free, now, exits);
        }
        else
            ExitsOf(seat, candidates, wanted, mandatory, free, now, exits);
        for (var index = first; index < exits.Count; index++)
        {
            _seatExits[seat * 5 + (int)exits[index].Tier]++;
            if (exits[index].Tier == ExitTier.Far && ExitGroupOf(exits[index].Id) is { } group)
                NoteFarExit(seat, ExitLiving(group), now + _roleQuarantine);
        }
    }

    /// <summary>The seat's state as the view manager gives it, null when the seat has none.</summary>
    private ViewSeatState? SeatOfView(int seat, DateTimeOffset now)
    {
        var state = default(ViewSeatState);
        if (ViewSeatHook is { } hook)
            state = hook(seat, now);
        else
            ViewSeatOf(seat, now, ref state);
        return state.Known ? state : null;
    }

    private List<ExitCandidate> ExitCandidates(int seat, ViewSeatState state, Group? wanted, DateTimeOffset now)
    {
        var candidates = _exitCandidates;
        candidates.Clear();
        var wantedKey = wanted is null ? 0L : ShareKey(ExitOwn(wanted, state.Team), DistanceTo(wanted, state.From), wanted.Priority, 0);
        if (ViewHeldHook is { } hook)
            foreach (var (objectId, entered, mandatory) in hook(seat, now))
                AddExitCandidate(seat, state, wanted, wantedKey, objectId, entered, mandatory);
        else
        {
            var held = _exitHeld;
            held.Clear();
            ViewHeldOf(seat, now, held);
            foreach (var (objectId, entered) in held)
                AddExitCandidate(seat, state, wanted, wantedKey, objectId, entered, false);
        }
        return candidates;
    }

    private void AddExitCandidate(int seat, ViewSeatState state, Group? wanted, long wantedKey, ushort objectId, DateTimeOffset entered, bool given)
    {
        if (ExitGroupOf(objectId) is not { } group || group.PracticeOfficer)
            return;
        var members = ExitLiving(group);
        if (members == 0)
            return;
        var rankedBefore = wanted is not null && wanted != group &&
            ShareKey(ExitOwn(group, state.Team), DistanceTo(group, state.From), group.Priority, 0) < wantedKey;
        _exitCandidates.Add(new ExitCandidate(objectId, ExitDistance(group, seat, state.Place), entered, given, rankedBefore, members,
            group.IsSoldier));
    }

    private static bool ExitOwn(Group group, int team) => team is 0 or 1 && group.Source.Team == team;

    /// <summary>The group's living members.</summary>
    private static int ExitLiving(Group group)
    {
        var living = 0;
        foreach (var alive in group.Alive)
            if (alive)
                living++;
        return living;
    }

    private int ExitDistance(Group group, int seat, (int X, int Z) place)
    {
        for (var member = 0; member < group.Roles.Length; member++)
        {
            if (!group.Alive[member] || group.Roles[member] == 0)
                continue;
            var distance = -1;
            if (ViewDistanceHook is { } hook)
                distance = hook(group.Roles[member], seat);
            else
                ViewDistanceOf(group.Roles[member], seat, ref distance);
            if (distance >= 0)
                return distance;
            break;
        }
        return DistanceTo(group, place);
    }

    /// <summary>Whether the seat must keep a candidate (its mandatory classes), asked when the order of the exits reaches it.</summary>
    private bool ExitKeeps(int seat, ExitCandidate item, DateTimeOffset now)
    {
        ExitKeepsAskedHook++;
        if (ViewHeldHook is not null)
            return item.Given;
        var keep = false;
        ViewKeepsOf(seat, item.ObjectId, now, ref keep);
        return keep;
    }

    /// <summary>The pool of a candidate: the fresh ones apart, the others by the tier of their distance.</summary>
    private static ExitTier ExitPool(ExitCandidate item, DateTimeOffset now) =>
        now - item.Entered < FreshHold ? ExitTier.Fresh : ExitTierOf(item.Distance);

    /// <summary>The order of a tier: the farthest first, the lower object first on a tie.</summary>
    private static bool ExitFirst(ExitCandidate item, ExitCandidate best) =>
        item.Distance != best.Distance ? item.Distance > best.Distance : item.ObjectId < best.ObjectId;

    private void ExitsOf(int seat, List<ExitCandidate> candidates, int wanted, bool mandatory, int free, DateTimeOffset now,
        List<(ushort Id, ExitTier Tier)> exits)
    {
        if (free >= wanted)
            return;
        var need = wanted - free;
        var limit = mandatory ? ExitMandatoryRoles : ExitRankedRoles;
        var last = mandatory ? ExitTier.Fresh : ExitTier.Mid;
        var taken = ExitTaken(candidates.Count);
        var freed = 0;
        var evicted = 0;
        for (var tier = ExitTier.Far; tier <= last; tier++)
            while (true)
            {
                var next = -1;
                for (var index = 0; index < candidates.Count; index++)
                    if (!taken[index] && !candidates[index].RankedBefore && ExitPool(candidates[index], now) == tier &&
                        (next < 0 || ExitFirst(candidates[index], candidates[next])))
                        next = index;
                if (next < 0)
                    break;
                taken[next] = true;
                var item = candidates[next];
                if (freed >= need)
                    return;
                if (ExitKeeps(seat, item, now))
                    continue;
                if (evicted + item.Members > limit)
                    return;
                exits.Add((item.ObjectId, tier));
                freed += item.Members;
                evicted += item.Members;
            }
    }

    /// <summary>
    /// The taken marks for <paramref name="count"/> candidates, all clear: the field's buffer, grown when a seat has more.
    /// </summary>
    private Span<bool> ExitTaken(int count)
    {
        if (_exitTaken.Length < count)
            _exitTaken = new bool[Math.Max(count, _exitTaken.Length * 2)];
        var taken = _exitTaken.AsSpan(0, count);
        taken.Clear();
        return taken;
    }

    /// <summary>The reserve's order: soldiers first, then the farthest, then the lower object.</summary>
    private static bool ReserveFirst(ExitCandidate item, ExitCandidate best) =>
        item.Soldier != best.Soldier ? item.Soldier : ExitFirst(item, best);

    private void ReserveExits(int seat, List<ExitCandidate> candidates, int need, DateTimeOffset now, List<(ushort Id, ExitTier Tier)> exits)
    {
        var taken = ExitTaken(candidates.Count);
        var freed = 0;
        var evicted = 0;
        while (true)
        {
            var next = -1;
            for (var index = 0; index < candidates.Count; index++)
            {
                var item = candidates[index];
                if (taken[index] || item.RankedBefore || now - item.Entered < FreshHold || item.Distance < ExitFarDistance)
                    continue;
                if (next < 0 || ReserveFirst(item, candidates[next]))
                    next = index;
            }
            if (next < 0)
                return;
            taken[next] = true;
            var chosen = candidates[next];
            if (freed >= need)
                return;
            if (ExitKeeps(seat, chosen, now))
                continue;
            if (evicted + chosen.Members > ExitRankedRoles)
                return;
            exits.Add((chosen.ObjectId, ExitTier.Far));
            freed += chosen.Members;
            evicted += chosen.Members;
        }
    }

    /// <summary>
    /// The group of a layout object, or null: at its place in the group list when known (<see cref="_exitIndex"/>), else the first group of
    /// that object.
    /// </summary>
    private Group? ExitGroupOf(ushort objectId)
    {
        var known = objectId < _exitIndex.Length;
        var at = known ? _exitIndex[objectId] - 1 : -1;
        if (at >= 0 && at < _groups.Count && _groups[at].Source.ObjectId == objectId)
            return _groups[at];
        for (var index = 0; index < _groups.Count; index++)
            if (_groups[index].Source.ObjectId == objectId)
            {
                if (known)
                    _exitIndex[objectId] = index + 1;
                return _groups[index];
            }
        return null;
    }

    /// <summary>The exits a seat's view had since the field was built, by tier.</summary>
    internal (int Far, int Mid, int Near45, int Inner, int Fresh) ExitCountsOf(int seat) =>
        seat is >= 0 and < ArenaBattleCodec.RoleCount
            ? (_seatExits[seat * 5], _seatExits[seat * 5 + 1], _seatExits[seat * 5 + 2], _seatExits[seat * 5 + 3], _seatExits[seat * 5 + 4])
            : default;
}
