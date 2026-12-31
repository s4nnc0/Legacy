namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>The Ticks a seat's full steps are apart.</summary>
    public const int ViewSeatPhases = 4;

    /// <summary>A group fighting a player this near to the seat's player is mandatory for the seat.</summary>
    public const int HotRadius = 45;

    private const int ViewSeats = ArenaBattleCodec.RoleCount;
    private const int FirstLieutenantId = 120;

    private SeatView?[]? _seatViews;
    private Func<ushort, int, DateTimeOffset>? _engagedOf;

    /// <summary>
    /// The match's own records of the fights (world id × 8 + seat: the latest time that seat's player fought that id), read directly by
    /// <see cref="EngagedAt"/> when the match gives them.
    /// </summary>
    private DateTimeOffset[]? _engagedRows;
    private Func<int, ushort, bool>? _handoverOf;
    private Func<ushort, int, int>? _seatDistanceOf;
    private Func<IReadOnlyList<(int X, int Z)>>? _placesOf;
    private readonly SeatViewState?[] _viewStates = new SeatViewState?[ViewSeats];
    private readonly List<(int Seat, ViewDelta Delta)> _viewDeltas = [];
    private readonly bool[] _seatHere = new bool[ViewSeats];
    private readonly (int X, int Z)[] _seatPlace = new (int X, int Z)[ViewSeats];
    private readonly int[] _seatTeam = new int[ViewSeats];
    private readonly List<int> _fullSeats = [];
    private readonly bool[] _stepBlocked = new bool[ViewSeats];

    private readonly int[] _hotSeats = new int[ViewSeats];
    private long _viewTick;

    /// <summary>A step's exits for a wanted group without room (the signature of <c>ChooseExits</c>).</summary>
    internal delegate void ExitChoice(int seat, int wanted, bool mandatory, int free, DateTimeOffset now, List<(ushort, ExitTier)> exits);

    internal ExitChoice? ExitsHook { get; set; }

    internal Func<int, ushort, DateTimeOffset, bool>? ReturnClassHook { get; set; }

    internal Func<ushort, int, DateTimeOffset>? EngagedHook { get; set; }

    internal bool CandidatesOffHook { get; set; }

    /// <summary>The garrison of the base a seat's player is in, as a set for one <see cref="Wanted"/>.</summary>
    private readonly HashSet<Group> _garrisonNear = [];

    /// <summary>
    /// The group at each place of the field's group list when <see cref="Wanted"/> last read it, with its home, its object id and its
    /// activation radius plus 1, squared.
    /// </summary>
    private Group?[] _wantHomeGroup = [];
    private int[] _wantHomeX = [];
    private int[] _wantHomeZ = [];
    private ushort[] _wantHomeObject = [];
    private long[] _wantHomeRadius2 = [];

    private sealed class SeatViewState
    {
        /// <summary>The groups the seat's view holds, with the time each entered it.</summary>
        public readonly Dictionary<Group, DateTimeOffset> Held = [];
        public bool Stepped;
        public (int X, int Z) Previous;
        public DateTimeOffset PreviousAt;
        public (int X, int Z) Lead;
        public bool Moving;
    }

    /// <summary>Under wide, the match gives the field the seats' views and what they rank by.</summary>
    internal void UseViews(SeatView[]? views, Func<ushort, int, DateTimeOffset>? engagedAt, Func<int, ushort, bool>? handover,
        Func<ushort, int, int>? seatDistance, Func<IReadOnlyList<(int X, int Z)>>? places = null, DateTimeOffset[]? engagedRows = null)
    {
        if (_phase != NpcViewsPhase.Wide || views is null)
            return;
        if (views.Length != ViewSeats || views.Any(view => view is not { IsWide: true }))
            throw new ArgumentException("UseViews: one view under wide for each of the 8 seats.", nameof(views));
        _seatViews = views;
        _engagedOf = engagedAt;
        _engagedRows = engagedRows;
        _handoverOf = handover;
        _seatDistanceOf = seatDistance;
        _placesOf = places;
    }

    /// <summary>The groups that came into and left each seat's view in the latest streaming call (each seat's packets).</summary>
    internal IReadOnlyList<(int Seat, ViewDelta Delta)> TakeViewDeltas()
    {
        var taken = _viewDeltas.ToArray();
        _viewDeltas.Clear();
        return taken;
    }

    /// <summary>
    /// The groups that came into and left a seat's view in the latest streaming call (the seat is sent its own packets for them), each step
    /// taken once.
    /// </summary>
    internal ViewDelta SeatViewDelta(int seat, DateTimeOffset now, bool population)
    {
        if (_seatViews is null || seat is < 0 or >= ViewSeats)
            return ViewDelta.Empty;
        if (!population)
        {
            for (var index = 0; index < _viewDeltas.Count; index++)
                if (_viewDeltas[index].Seat == seat)
                {
                    var step = _viewDeltas[index].Delta;
                    _viewDeltas.RemoveAt(index);
                    return step;
                }
            return ViewDelta.Empty;
        }
        _woken.Clear();
        ResetSeatView(seat);
        if (_placesOf?.Invoke() is { } places)
            SeatsOf(places);
        if (!_seatHere[seat])
            return ViewDelta.Empty;
        var state = _viewStates[seat] = new SeatViewState();
        Lead(seat, state, now);
        var first = ViewStep(seat, state, now, first: true, mandatoryOnly: false);
        state.Stepped = true;
        return first;
    }

    /// <summary>Whether a seat runs its full step on Tick <paramref name="tick"/>.</summary>
    internal static bool ViewDue(int seat, long tick) => tick % ViewSeatPhases == seat % ViewSeatPhases;

    private void SweepViews(DateTimeOffset now)
    {
        if (_seatViews is not { } views)
            return;
        for (var seat = 0; seat < ViewSeats; seat++)
        {
            if (views[seat] is not { } view)
                continue;
            var state = _viewStates[seat];
            foreach (var role in view.BoundRoles().ToArray())
            {
                var id = view.BoundId(role);
                if (id >= _health.Length || _roleGroup[id] is not { } group || state is null || !state.Held.ContainsKey(group))
                    view.Release(role, now);
            }
            if (state is null)
                continue;
            List<Group>? left = null;
            foreach (var group in state.Held.Keys)
                if (!group.Active || !Bound(view, group))
                    (left ??= []).Add(group);
            if (left is null)
                continue;
            foreach (var group in left)
            {
                state.Held.Remove(group);
                group.Holders &= ~(1 << seat);
            }
        }
    }

    /// <summary>Whether every living member of the group with an id has its role in the view.</summary>
    private static bool Bound(SeatView view, Group group)
    {
        for (var member = 0; member < group.Roles.Length; member++)
            if (group.Alive[member] && group.Roles[member] != 0 && !view.TryLocal(group.Roles[member], out _))
                return false;
        return true;
    }

    /// <summary>
    /// One Tick of the views under wide: the seats of the battle, a seat that left gives its groups back, a group no seat holds goes quiet,
    /// and every populated seat runs its step.
    /// </summary>
    private void StreamViews(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players)
    {
        if (_seatViews is not { } views)
            return;
        _viewDeltas.Clear();
        SeatsOf(players);
        for (var seat = 0; seat < ViewSeats; seat++)
            if (!_seatHere[seat] && _viewStates[seat] is { } gone)
            {
                foreach (var group in gone.Held.Keys)
                    group.Holders &= ~(1 << seat);
                _viewStates[seat] = null;
                views[seat]!.Reset();
            }
        // A group the world took back in this call (a return) leaves the views now; its roles stay bound until its S2C 33.
        for (var seat = 0; seat < ViewSeats; seat++)
            if (_viewStates[seat] is { } state)
                ForgetTaken(seat, state);
        SettleQuiet(now);
        var tick = _viewTick++;
        _fullSeats.Clear();
        for (var seat = 0; seat < ViewSeats; seat++)
        {
            if (!_seatHere[seat] || _viewStates[seat] is not { } state)
                continue;
            var full = ViewDue(seat, tick);
            if (full)
            {
                Lead(seat, state, now);
                _fullSeats.Add(seat);
            }
            var delta = ViewStep(seat, state, now, full && !state.Stepped, !full);
            if (full)
                state.Stepped = true;
            if (delta.Entering.Count > 0 || delta.Leaving.Count > 0)
                _viewDeltas.Add((seat, delta));
        }
    }

    /// <summary>The groups the world took back (no longer materialized) leave the seat's view, without an exit of its own.</summary>
    private static void ForgetTaken(int seat, SeatViewState state)
    {
        List<Group>? taken = null;
        foreach (var group in state.Held.Keys)
            if (!group.Active)
                (taken ??= []).Add(group);
        if (taken is null)
            return;
        foreach (var group in taken)
        {
            state.Held.Remove(group);
            group.Holders &= ~(1 << seat);
        }
    }

    /// <summary>The seats of the places given to <see cref="Stream"/> (their participants, their teams).</summary>
    private void SeatsOf(IReadOnlyList<(int X, int Z)> players)
    {
        Array.Clear(_seatHere);
        var ids = SharePlayerIds?.Invoke();
        var byId = ids is not null && ids.Count == players.Count;
        var teams = TeamsOf(players.Count);
        for (var index = 0; index < players.Count; index++)
        {
            var seat = byId ? ids![index] : index;
            if (seat is < 0 or >= ViewSeats)
                continue;
            _seatHere[seat] = true;
            _seatPlace[seat] = players[index];
            _seatTeam[seat] = teams[index];
        }
        for (var seat = 0; seat < ViewSeats; seat++)
        {
            var hot = 0;
            for (var other = 0; other < ViewSeats; other++)
                if (other != seat && _seatHere[other] && Apart(_seatPlace[other], _seatPlace[seat]) <= HotRadius)
                    hot |= 1 << other;
            _hotSeats[seat] = hot;
        }
    }

    /// <summary>A group no seat holds and no seat's view names goes quiet.</summary>
    private void SettleQuiet(DateTimeOffset now)
    {
        foreach (var group in _groups)
            if (group.Active && group.Holders == 0 && !NamedByAnyView(group))
                Quiet(group, now);
    }

    /// <summary>The seat's point ahead.</summary>
    private void Lead(int seat, SeatViewState state, DateTimeOffset now)
    {
        var place = _seatPlace[seat];
        state.Lead = place;
        state.Moving = false;
        var since = now - state.PreviousAt;
        if (state.PreviousAt != default && since > TimeSpan.Zero && since <= ShareSpeedWindow)
        {
            var seconds = since.TotalSeconds;
            var vx = (place.X - state.Previous.X) / seconds;
            var vz = (place.Z - state.Previous.Z) / seconds;
            var speed = Math.Sqrt(vx * vx + vz * vz);
            if (speed is >= ShareSpeedLow and <= ShareSpeedHigh)
            {
                var ahead = Math.Min(ShareLeadLimit, speed * ShareLeadTime.TotalSeconds);
                state.Lead = ((int)Math.Round(place.X + vx / speed * ahead), (int)Math.Round(place.Z + vz / speed * ahead));
                state.Moving = true;
            }
        }
        state.Previous = place;
        state.PreviousAt = now;
    }

    /// <summary>The lieutenants the match has: bit p for lieutenant p, whose record 120 + p no NPC member takes.</summary>
    private int LieutenantRecords()
    {
        var records = 0;
        for (var master = 0; master < ViewSeats; master++)
            if (FirstLieutenantId + master < _health.Length && _roleFreeAt[FirstLieutenantId + master] == DateTimeOffset.MaxValue)
                records |= 1 << master;
        return records;
    }

    /// <summary>
    /// One step of a seat's view: the wanted groups not in the view, in order; each with room comes whole (the cap after the first group,
    /// never in the seat's first step).
    /// </summary>
    private ViewDelta ViewStep(int seat, SeatViewState state, DateTimeOffset now, bool first, bool mandatoryOnly)
    {
        var view = _seatViews![seat]!;
        var lieutenants = LieutenantRecords();
        var free = view.Available(now, lieutenants);
        var reserve = 0;
        ReserveStep(seat, now, ref reserve);
        List<ArenaNpcGroup>? entering = null;
        List<(ushort Id, ExitTier Tier)>? leaving = null;
        var rolesIn = 0;
        _stepBlocked[seat] = false;
        foreach (var (group, mandatory) in Wanted(seat, state, now, mandatoryOnly))
        {
            var members = Living(group);
            var came = entering?.Count ?? 0;
            _stepBlocked[seat] = true;
            if (came > 0 && !first && (came >= ShareCapGroups || rolesIn + members > ShareCapRoles))
                break;
            var room = mandatory || DistanceTo(group, _seatPlace[seat]) <= AreaRadius ? free : free - reserve;
            if (room >= members)
            {
                if (!Enter(seat, group, view, state, now, lieutenants))
                    break;
                (entering ??= []).Add(PresentOf(group));
                free -= members;
                rolesIn += members;
                _stepBlocked[seat] = false;
                continue;
            }
            var exits = new List<(ushort, ExitTier)>();
            if (ExitsHook is { } hook)
                hook(seat, members, mandatory, free, now, exits);
            else
                ChooseExits(seat, members, mandatory, free, now, exits);
            foreach (var (objectId, tier) in exits)
            {
                if (HeldOf(state, objectId) is not { } victim)
                    continue;
                if (!ExitReleased(seat, objectId))
                    continue;
                state.Held.Remove(victim);
                DropGroup(seat, victim, now);
                (leaving ??= []).Add((objectId, tier));
            }
            break;
        }
        return new ViewDelta(entering ?? [], leaving ?? []);
    }

    /// <summary>
    /// The group enters the seat's view: the world holds it for the seat (it wakes if quiet), each living member takes a role.
    /// </summary>
    private bool Enter(int seat, Group group, SeatView view, SeatViewState state, DateTimeOffset now, int lieutenants)
    {
        if (!HoldGroup(seat, group, now))
            return false;
        foreach (var id in group.Roles)
        {
            if (id == 0 || view.TryLocal(id, out _))
                continue;
            if (!view.TryTakeFree(now, lieutenants, out var role))
                throw new InvalidOperationException($"view of p{seat}: no free role for a group the budget let in");
            view.Bind(id, role, now);
        }
        state.Held[group] = now;
        return true;
    }

    /// <summary>The group as event 29 shows it: its living members' world ids, the last one the leader.</summary>
    private static ArenaNpcGroup PresentOf(Group group)
    {
        var ids = new List<ushort>(group.Roles.Length);
        for (var member = 0; member < group.Roles.Length; member++)
            if (group.Alive[member] && group.Roles[member] != 0)
                ids.Add(group.Roles[member]);
        return ArenaNpcGroup.Of(group.Source, ids[^1], ids[..^1]);
    }

    private static Group? HeldOf(SeatViewState state, ushort objectId)
    {
        foreach (var group in state.Held.Keys)
            if (group.Source.ObjectId == objectId)
                return group;
        return null;
    }

    /// <summary>The seat's wanted groups not in its view: the mandatory ones by class, then the ranked ones.</summary>
    private List<(Group Group, bool Mandatory)> Wanted(int seat, SeatViewState state, DateTimeOffset now, bool mandatoryOnly)
    {
        var place = _seatPlace[seat];
        var team = _seatTeam[seat];
        var from = state.Moving ? state.Lead : place;
        var near = BaseNear(place, team);
        var mandatory = new List<(int Class, int Unit, int Distance, ushort Object, Group Group)>();
        var ranked = new List<(long Key, Group Group)>();
        var shortcut = !CandidatesOffHook && EngagedHook is null;
        // The garrison of the base the player is in (class 3): one set for the call, for the shortcut and for MandatoryClass.
        _garrisonNear.Clear();
        if (near >= 0)
            _garrisonNear.UnionWith(_bases[near].Garrison);
        var garrisonNear = _garrisonNear.Count > 0;
        var returnSpec = ReturnClassHook;
        var count = _groups.Count;
        if (_wantHomeGroup.Length < count)
        {
            var size = Math.Max(count, _wantHomeGroup.Length * 2);
            Array.Resize(ref _wantHomeGroup, size);
            Array.Resize(ref _wantHomeX, size);
            Array.Resize(ref _wantHomeZ, size);
            Array.Resize(ref _wantHomeObject, size);
            Array.Resize(ref _wantHomeRadius2, size);
        }
        for (var index = 0; index < count; index++)
        {
            var group = _groups[index];
            if (!ReferenceEquals(_wantHomeGroup[index], group))
            {
                var radius = (long)(group.IsSoldier ? SoldierActivationRadius : ActivationRadius) + 1;
                (_wantHomeGroup[index], _wantHomeX[index], _wantHomeZ[index], _wantHomeObject[index], _wantHomeRadius2[index]) =
                    (group, group.Source.X, group.Source.Z, group.Source.ObjectId, radius * radius);
            }
            int kind;
            if (shortcut && !group.PracticeOfficer && !group.Active && !group.NeedsRearm && group.Holders == 0 && !(garrisonNear && _garrisonNear.Contains(group)))
            {
                if (group.Defeated)
                    continue;
                var seen = false;
                if (returnSpec is not null)
                    seen = returnSpec(seat, _wantHomeObject[index], now);
                else
                    ReturnClass(seat, _wantHomeObject[index], now, ref seen);
                if (!seen && (mandatoryOnly || !WithinActivation(index, place)) || !AnyLiving(group))
                    continue;
                kind = seen ? 5 : 0;
            }
            else
            {
                if (group.Defeated || (group.Holders & (1 << seat)) != 0 && state.Held.ContainsKey(group) || !AnyLiving(group))
                    continue;
                kind = MandatoryClassOf(seat, group, now, garrisonNear && _garrisonNear.Contains(group));
            }
            // A group whose leader fell comes back only whole, with its return (event 15 re-arms it), as on the shared path.
            if (group.LeaderDown && kind is not (2 or 6))
                continue;
            if (kind > 0)
                mandatory.Add((kind, kind == 3 && !IsKey(group.Source.Role) ? 1 : 0, kind == 3 ? DistanceTo(group, place) : 0,
                    group.Source.ObjectId, group));
            else if (!mandatoryOnly && WithinActivation(index, place))
                ranked.Add((ShareKey(team is 0 or 1 && group.Source.Team == team, DistanceTo(group, from), group.Priority,
                    group.Source.ObjectId), group));
        }
        mandatory.Sort((a, b) => a.Class != b.Class ? a.Class.CompareTo(b.Class) : a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) :
            a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Object.CompareTo(b.Object));
        ranked.Sort((a, b) => a.Key.CompareTo(b.Key));
        var wanted = new List<(Group, bool)>(mandatory.Count + ranked.Count);
        foreach (var item in mandatory)
            wanted.Add((item.Group, true));
        foreach (var item in ranked)
            wanted.Add((item.Group, false));
        return wanted;
    }

    /// <summary>Whether a member of the group lives (<see cref="Living"/> above 0), from its first living member.</summary>
    private static bool AnyLiving(Group group) => Array.IndexOf(group.Alive, true) >= 0;

    private bool WithinActivation(int index, (int X, int Z) place)
    {
        var dx = (long)_wantHomeX[index] - place.X;
        var dz = (long)_wantHomeZ[index] - place.Z;
        return dx * dx + dz * dz < _wantHomeRadius2[index];
    }

    /// <summary>The mandatory class of a group for a seat, or 0.</summary>
    private int MandatoryClass(int seat, Group group, DateTimeOffset now, int near) =>
        MandatoryClassOf(seat, group, now, near >= 0 && _bases[near].Garrison.Contains(group));

    /// <summary>The mandatory class of a group for a seat, or 0, given whether it holds the base the player is in.</summary>
    private int MandatoryClassOf(int seat, Group group, DateTimeOffset now, bool garrison)
    {
        if (group.PracticeOfficer) return 1;
        var place = _seatPlace[seat];
        if ((group.Holders & (1 << seat)) != 0 && _handoverOf is { } handover)
            foreach (var id in group.Roles)
                if (id != 0 && handover(seat, id))
                    return 1;
        // A group without ids has no fight on any of them.
        var fought = group.Active || EngagedHook is not null;
        if (fought && now - EngagedAt(group, seat) < EngagementHold)
            return 2;
        if (garrison)
            return 3;
        if (group.NeedsRearm && DistanceTo(group, place) <= ReturnRadius)
            return 4;
        var seen = false;
        if (ReturnClassHook is { } hook)
            seen = hook(seat, group.Source.ObjectId, now);
        else
            ReturnClass(seat, group.Source.ObjectId, now, ref seen);
        if (seen)
            return 5;
        for (var others = fought ? _hotSeats[seat] : 0; others != 0; others &= others - 1)
            if (now - EngagedAt(group, System.Numerics.BitOperations.TrailingZeroCount(others)) < EngagementHold)
                return 6;
        return 0;
    }

    /// <summary>The latest fight of a seat's player with a member of the group since the group took its ids.</summary>
    private DateTimeOffset EngagedAt(Group group, int seat)
    {
        if (EngagedHook is { } hook)
            return hook(group.Source.ObjectId, seat);
        var latest = DateTimeOffset.MinValue;
        if (_engagedRows is { } rows)
        {
            // The match's records as its own reader takes them: id × 8 + seat, nothing beyond them or for a seat outside 0..7.
            var woke = group.Source.ObjectId < _activatedAt.Length ? _activatedAt[group.Source.ObjectId] : DateTimeOffset.MinValue;
            if (seat is >= 0 and < ViewSeats)
                foreach (var id in group.Roles)
                    if (id != 0 && (long)id * ViewSeats + seat < rows.Length && rows[id * ViewSeats + seat] is var at && at > latest &&
                        at >= woke)
                        latest = at;
        }
        else if (_engagedOf is { } engaged)
        {
            var woke = group.Source.ObjectId < _activatedAt.Length ? _activatedAt[group.Source.ObjectId] : DateTimeOffset.MinValue;
            foreach (var id in group.Roles)
                if (id != 0 && engaged(id, seat) is var at && at > latest && at >= woke)
                    latest = at;
        }
        return latest;
    }

    private static int Apart((int X, int Z) a, (int X, int Z) b) =>
        (int)Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Z - b.Z) * (a.Z - b.Z));

    // ---- what the rest of the match asks a view (streaming, holders, exits)

    /// <summary>The groups (layout objects) a seat's view holds, with the time each entered it.</summary>
    internal IReadOnlyList<(ushort ObjectId, DateTimeOffset Entered)> HeldBy(int seat) =>
        seat is >= 0 and < ViewSeats && _viewStates[seat] is { } state
            ? [.. state.Held.Select(item => (item.Key.Source.ObjectId, item.Value))]
            : [];

    /// <summary>The time the object's group entered a seat's view, or default when the view does not hold it.</summary>
    internal DateTimeOffset EnteredAt(int seat, ushort objectId) =>
        seat is >= 0 and < ViewSeats && _viewStates[seat] is { } state && HeldOf(state, objectId) is { } group ? state.Held[group] : default;

    /// <summary>The mandatory class of the object's group for a seat now, or 0.</summary>
    internal int MandatoryClassFor(int seat, ushort objectId, DateTimeOffset now) =>
        seat is >= 0 and < ViewSeats && _seatHere[seat] && GroupOf(objectId) is { } group
            ? MandatoryClass(seat, group, now, BaseNear(_seatPlace[seat], _seatTeam[seat]))
            : 0;

    /// <summary>The place of a seat's player at the last streaming call.</summary>
    internal (int X, int Z) SeatPlaceOf(int seat) => _seatPlace[seat];

    /// <summary>The distance from a seat's player to a world id (the match's measure), or −1.</summary>
    internal int SeatDistance(ushort id, int seat) => _seatDistanceOf?.Invoke(id, seat) ?? -1;

    /// <summary>
    /// A new population of a seat (a new Battle connection): the seat's view gives every group back and holds nothing; its next step is its
    /// first again.
    /// </summary>
    internal void ResetSeatView(int seat)
    {
        if (_seatViews is null || seat is < 0 or >= ViewSeats)
            return;
        if (_viewStates[seat] is { } state)
            foreach (var group in state.Held.Keys)
                group.Holders &= ~(1 << seat);
        _viewStates[seat] = null;
        _seatViews[seat]!.Reset();
        _viewDeltas.RemoveAll(item => item.Seat == seat);
    }
}
