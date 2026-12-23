namespace Legacy.Server.Battle;

/// <summary>
/// The layout objects' side of the field (testing.npcViews wide): what the radar of a client that holds none of a group's members must be
/// told.
/// </summary>
public sealed partial class ArenaNpcField
{
    /// <summary>The state of a layout object's group as the object events tell it.</summary>
    public enum ObjectFall : byte
    {
        /// <summary>Its leader stands (a group that came back is standing again).</summary>
        Standing,

        /// <summary>Its leader fell and members stand (S2C 63).</summary>
        LeaderDown,

        /// <summary>Every member fell by a hit or with its tower (S2C 20).</summary>
        Down,

        /// <summary>Retired with a fallen base's garrison while members stood: no object event, and the group never comes back.</summary>
        Gone,
    }

    /// <summary>The fall state of the group of a layout object (<see cref="ObjectFall.Standing"/> for an object of no group).</summary>
    internal ObjectFall FallOf(ushort objectId)
    {
        foreach (var group in _groups)
            if (group.Source.ObjectId == objectId)
                return FallOf(group);
        return ObjectFall.Standing;
    }

    /// <summary>
    /// Every group's layout object with its fall state, in the world's order (into <paramref name="falls"/>, cleared first).
    /// </summary>
    internal void ObjectFalls(List<(ushort ObjectId, ObjectFall Fall)> falls)
    {
        falls.Clear();
        foreach (var group in _groups)
            falls.Add((group.Source.ObjectId, FallOf(group)));
    }

    /// <summary>
    /// The layout object of an NPC id's group: a living member's, or a member that fell by a hit (until the field gives its id to another
    /// member); null otherwise.
    /// </summary>
    internal ushort? FallenObjectOf(ushort role)
    {
        if (!IsNpcRole(role) || role >= _roleGroup.Length)
            return null;
        if (_roleGroup[role] is { } group)
            return group.Source.ObjectId;
        return role < _fallenObject.Length && _fallenObject[role] > 0 ? (ushort)(_fallenObject[role] - 1) : null;
    }

    private static ObjectFall FallOf(Group group) =>
        group.Defeated
            ? group.Alive.Any(alive => alive) ? ObjectFall.Gone : ObjectFall.Down
            : group.LeaderDown ? ObjectFall.LeaderDown : ObjectFall.Standing;
}
