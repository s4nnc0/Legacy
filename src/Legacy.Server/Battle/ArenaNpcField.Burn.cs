namespace Legacy.Server.Battle;

/// <summary>The burn's side of the field: a live NPC role's Life lowered with no fall, team, meter, capture or drop.</summary>
public sealed partial class ArenaNpcField
{
    /// <summary>Lowers a live NPC role's Life to <paramref name="life"/>, never below 1; false when nothing changed.</summary>
    internal bool TryBurn(ushort role, ushort life)
    {
        if (!IsNpcRole(role) || _roleGroup[role] is null || _health[role] <= 1 || life >= _health[role])
            return false;
        _health[role] = Math.Max((ushort)1, life);
        return true;
    }
}
