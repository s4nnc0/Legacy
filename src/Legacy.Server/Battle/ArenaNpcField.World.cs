namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>
    /// The order this world hands its NPC ids out in (<see cref="NpcIds.PoolOf(NpcViewsPhase)"/> of the phase it was built with).
    /// </summary>
    private readonly ushort[] _pool;

    /// <summary>Under wide: the groups that woke (took new ids) since the streaming call began, in their order.</summary>
    private readonly List<Group> _woken = [];

    /// <summary>An id of this world (its NPC members and lieutenants: 8 up to the capacity it was built with).</summary>
    private bool IsWorldId(ushort id) => id >= NpcIds.First && id < _health.Length;

    /// <summary>The members of a group that live.</summary>
    private static int Living(Group group)
    {
        var living = 0;
        foreach (var alive in group.Alive)
            if (alive)
                living++;
        return living;
    }

    private bool HoldGroup(int seat, Group group, DateTimeOffset now)
    {
        if (!group.Active && !Wake(group, now))
            return false;
        group.Holders |= 1 << seat;
        return true;
    }

    private void DropGroup(int seat, Group group, DateTimeOffset now)
    {
        group.Holders &= ~(1 << seat);
        if (group.Holders == 0 && group.Active && !NamedByAnyView(group))
            Quiet(group, now);
    }

    /// <summary>A quiet group wakes.</summary>
    private bool Wake(Group group, DateTimeOffset now)
    {
        var members = new List<int>(group.Alive.Length);
        for (var member = 0; member < group.Alive.Length; member++)
            if (group.Alive[member])
                members.Add(member);
        if (members.Count == 0)
            return false;
        var ids = TakeRoles(members.Count, now);
        if (ids is null)
            return false;
        var kept = _phase == NpcViewsPhase.Wide ? group.Kept : null;
        for (var index = 0; index < members.Count; index++)
        {
            var id = ids[index];
            var member = members[index];
            group.Roles[member] = id;
            _roleGroup[id] = group;
            ClearFallen(id);
            _roleMember[id] = member;
            var full = index == members.Count - 1 ? group.Source.LeaderHealth : group.Source.SubordinateHealth;
            _health[id] = kept is not null && kept[member] > 0 ? kept[member] : full;
            _clientLeader[id] = index == members.Count - 1;
        }
        group.Active = true;
        if (group.NeedsRearm)
        {
            group.NeedsRearm = false;
            _rearms.Add(group.Source.ObjectId);
        }
        NoteActivated(group, now);
        _woken.Add(group);
        return true;
    }

    /// <summary>
    /// The groups woken since the streaming call began, as their S2C 29 names them (the living members' new world ids, the last one the
    /// leader), appended to <paramref name="spawned"/>.
    /// </summary>
    private List<ArenaNpcGroup> Woken(List<ArenaNpcGroup> spawned)
    {
        foreach (var group in _woken)
            spawned.Add(PresentOf(group));
        _woken.Clear();
        return spawned;
    }

    /// <summary>
    /// Under wide: the groups a seat's population woke (<see cref="SeatViewDelta"/>), as their S2C 29 names them, for the match to take as
    /// new groups before it sends them.
    /// </summary>
    internal IReadOnlyList<ArenaNpcGroup> TakeWoken() => Woken([]);

    /// <summary>
    /// The group goes quiet: its ids go back to the world (each free after <see cref="RoleQuarantine"/>), each living member keeps its
    /// Life; it keeps its survivors, its home and its timers.
    /// </summary>
    private void Quiet(Group group, DateTimeOffset now)
    {
        group.Kept ??= new ushort[group.Source.GroupSize];
        for (var member = 0; member < group.Roles.Length; member++)
        {
            var id = group.Roles[member];
            if (id == 0)
                continue;
            group.Kept[member] = _health[id];
            _roleGroup[id] = null;
            _health[id] = 0;
            _roleFreeAt[id] = now + _roleQuarantine;
            group.Roles[member] = 0;
        }
        group.Active = false;
    }

    /// <summary>Whether any seat's view still names a member of the group.</summary>
    private bool NamedByAnyView(Group group)
    {
        if (_seatViews is not { } views)
            return false;
        foreach (var id in group.Roles)
        {
            if (id == 0)
                continue;
            foreach (var view in views)
                if (view is { IsWide: true } && view.TryLocal(id, out _))
                    return true;
        }
        return false;
    }

    /// <summary>The group of a layout object, or null.</summary>
    private Group? GroupOf(ushort objectId)
    {
        foreach (var group in _groups)
            if (group.Source.ObjectId == objectId)
                return group;
        return null;
    }
}
