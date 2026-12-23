namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>Keeps a role out of streaming for good (a lieutenant's role): no group ever takes it and it never counts as free.</summary>
    public bool Reserve(ushort role)
    {
        if (!IsWorldId(role) || _roleGroup[role] is not null || _roleFreeAt[role] == DateTimeOffset.MaxValue)
            return false;
        _roleFreeAt[role] = DateTimeOffset.MaxValue;
        return true;
    }
}
