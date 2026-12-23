namespace Legacy.Server.Battle;

/// <summary>
/// testing.npcViews wide: the members of a layout object's group read in place, for the ask before each exit of a view's step
/// (<see cref="ArenaMatch.ReleaseReady"/>, under the match lock).
/// </summary>
public sealed partial class ArenaNpcField
{
    public void PresentRolesOf(ushort objectId, List<ushort> roles)
    {
        roles.Clear();
        for (var index = 0; index < _groups.Count; index++)
        {
            var group = _groups[index];
            if (!group.Active || group.Source.ObjectId != objectId)
                continue;
            for (var member = 0; member < group.Source.GroupSize; member++)
                if (group.Alive[member] && group.Roles[member] != 0)
                    roles.Add(group.Roles[member]);
            if (roles.Count > 0)
                return;
        }
    }
}
