namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The distance from a role's member to the nearest player still in the battle, or −1 when its place is unknown.</summary>
    private int RoleDistanceToPlayer(ushort role)
    {
        if (role >= _npcPlaced.Length || !_npcPlaced[role])
            return -1;
        var x = _npcPlaces[role].X / 50;
        var z = _npcPlaces[role].Z / 50;
        var best = long.MaxValue;
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_gone[p])
                continue;
            var dx = (long)_positions[p].X - x;
            var dz = (long)_positions[p].Z - z;
            best = Math.Min(best, dx * dx + dz * dz);
        }
        return best == long.MaxValue ? -1 : (int)Math.Sqrt(best);
    }
}
