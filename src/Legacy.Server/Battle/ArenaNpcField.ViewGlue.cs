namespace Legacy.Server.Battle;

/// <summary>Under <see cref="NpcViewsPhase.Wide"/>.</summary>
public sealed partial class ArenaNpcField
{
    /// <summary>
    /// The waiting groups within the activation radius of the seat's player for <see cref="RankedHead"/>, with their key (reused).
    /// </summary>
    private readonly List<(long Key, Group Group)> _rankedHead = [];

    private Group?[] _headGroup = [];
    private int[] _headX = [];
    private int[] _headZ = [];
    private long[] _headRadius2 = [];

    partial void ViewSeatOf(int seat, DateTimeOffset now, ref ViewSeatState state)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ViewSeats || _seatViews?[seat] is not { } view || !_seatHere[seat] || _viewStates[seat] is not { } viewState)
            return;
        var place = _seatPlace[seat];
        state = new ViewSeatState(true, place, viewState.Moving ? viewState.Lead : place, _seatTeam[seat],
            view.Available(now, LieutenantRecords()), !viewState.Stepped);
    }

    partial void ViewHeldOf(int seat, DateTimeOffset now, List<(ushort ObjectId, DateTimeOffset Entered)> held)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ViewSeats || !_seatHere[seat] || _viewStates[seat] is not { } viewState)
            return;
        foreach (var (group, entered) in viewState.Held)
            held.Add((group.Source.ObjectId, entered));
    }

    partial void ViewKeepsOf(int seat, ushort objectId, DateTimeOffset now, ref bool keep)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ViewSeats || !_seatHere[seat] || ExitGroupOf(objectId) is not { } group)
            return;
        keep = MandatoryClass(seat, group, now, BaseNear(_seatPlace[seat], _seatTeam[seat])) > 0;
    }

    /// <summary>The group the seat's step stopped at.</summary>
    partial void ViewWantedOf(int seat, DateTimeOffset now, bool mandatory, ref ushort objectId)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ViewSeats || !_seatHere[seat] || _viewStates[seat] is not { } viewState)
            return;
        if (!mandatory)
        {
            if (RankedHead(seat, viewState, now) is { } head)
                objectId = head.Source.ObjectId;
            return;
        }
        foreach (var (group, isMandatory) in Wanted(seat, viewState, now, mandatoryOnly: true))
            if (isMandatory)
            {
                objectId = group.Source.ObjectId;
                return;
            }
    }

    /// <summary>The first ranked group of the seat's wanted list.</summary>
    private Group? RankedHead(int seat, SeatViewState state, DateTimeOffset now)
    {
        var place = _seatPlace[seat];
        var team = _seatTeam[seat];
        var from = state.Moving ? state.Lead : place;
        var ranked = _rankedHead;
        ranked.Clear();
        var count = _groups.Count;
        if (_headGroup.Length < count)
        {
            var size = Math.Max(count, _headGroup.Length * 2);
            Array.Resize(ref _headGroup, size);
            Array.Resize(ref _headX, size);
            Array.Resize(ref _headZ, size);
            Array.Resize(ref _headRadius2, size);
        }
        for (var index = 0; index < count; index++)
        {
            var group = _groups[index];
            if (!ReferenceEquals(_headGroup[index], group))
            {
                var radius = (long)(group.IsSoldier ? SoldierActivationRadius : ActivationRadius) + 1;
                (_headGroup[index], _headX[index], _headZ[index], _headRadius2[index]) = (group, group.Source.X, group.Source.Z, radius * radius);
            }
            var dx = (long)_headX[index] - place.X;
            var dz = (long)_headZ[index] - place.Z;
            if (dx * dx + dz * dz >= _headRadius2[index] ||
                group.Defeated || group.LeaderDown || state.Held.ContainsKey(group) || ExitLiving(group) == 0)
                continue;
            ranked.Add((ShareKey(team is 0 or 1 && group.Source.Team == team, DistanceTo(group, from), group.Priority,
                group.Source.ObjectId), group));
        }
        if (ranked.Count == 0)
            return null;
        var near = BaseNear(place, team);
        while (ranked.Count > 0)
        {
            var best = 0;
            for (var index = 1; index < ranked.Count; index++)
                if (ranked[index].Key < ranked[best].Key)
                    best = index;
            var group = ranked[best].Group;
            if (MandatoryClass(seat, group, now, near) == 0)
            {
                ranked.Clear();
                return group;
            }
            ranked[best] = ranked[^1];
            ranked.RemoveAt(ranked.Count - 1);
        }
        return null;
    }

    partial void ViewDistanceOf(ushort id, int seat, ref int distance)
    {
        if (!ViewsOn)
            return;
        distance = SeatDistance(id, seat);
    }
}
