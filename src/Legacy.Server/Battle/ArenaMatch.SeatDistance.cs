namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>How long after its return a returned formation's seats are watched for the <c>respawn:</c> lines.</summary>
    private static readonly TimeSpan SeatRespawnWindow = TimeSpan.FromSeconds(10);

    /// <summary>Per returned formation (layout object): the seats whose view took it since its return (bit s = seat s).</summary>
    private readonly Dictionary<ushort, int> _returnSeats = [];

    internal Func<ushort, int>? SeatHoldersHook { get; set; }

    partial void RoleDistanceToSeat(ushort id, int seat, ref int distance)
    {
        if (!ViewsOn)
            return;
        distance = SeatMemberDistance(id, seat);
    }

    /// <summary>The distance from the player of <paramref name="seat"/> to the nearest living member of the id's group, or −1.</summary>
    private int SeatMemberDistance(ushort id, int seat)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount || _gone[seat] || !SeatInMatch(seat))
            return -1;
        var members = _npcs.RolesOfGroupOf(id);
        var best = long.MaxValue;
        if (members.Count == 0)
            best = SquareToSeat(id, seat);
        else
            for (var index = 0; index < members.Count; index++)
                if (members[index] != 0 && _npcs.HealthOf(members[index]) > 0)
                    best = Math.Min(best, SquareToSeat(members[index], seat));
        return best == long.MaxValue ? -1 : (int)Math.Sqrt(best);
    }

    /// <summary>
    /// Whether a participant of the match has the seat (asked for every candidate of an exit choice: no closure, no enumerator).
    /// </summary>
    private bool SeatInMatch(int seat)
    {
        for (var index = 0; index < Participants.Count; index++)
            if (Participants[index].Index == seat)
                return true;
        return false;
    }

    private long SquareToSeat(ushort role, int seat)
    {
        if (role >= _npcPlaced.Length || !_npcPlaced[role])
            return long.MaxValue;
        var dx = (long)_positions[seat].X - _npcPlaces[role].X / 50;
        var dz = (long)_positions[seat].Z - _npcPlaces[role].Z / 50;
        return dx * dx + dz * dz;
    }

    /// <summary>Under wide: the <c>respawn:</c> line of each seat whose view took a returned formation since the last call.</summary>
    private void NoteSeatRespawns(DateTimeOffset now)
    {
        if (_returnsDue.Count == 0)
            return;
        List<ushort>? done = null;
        foreach (var (objectId, due) in _returnsDue)
        {
            var holders = SeatHoldersHook is { } hook ? hook(objectId) : _npcs.HoldersOf(objectId);
            var back = _npcs.ReturnedAtOf(objectId);
            _returnSeats.TryGetValue(objectId, out var seen);
            for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
            {
                if ((holders & (1 << seat)) == 0 || (seen & (1 << seat)) != 0 || _gone[seat] || !SeatInMatch(seat))
                    continue;
                var delay = (now - due.Due).TotalSeconds;
                if (seen == 0)
                {
                    _windowMaterialized++;
                    _windowDelay += delay;
                }
                seen |= 1 << seat;
                if (_respawnLines++ >= RespawnLines)
                    continue;
                var (home, distance) = SeatHomeDistance(objectId, seat);
                AuthorityLine($"respawn: object {objectId} p{seat}: its view took it +{delay:0.0} s after due " +
                    $"(+{(now - due.CaptainDown).TotalSeconds:0.0} s after its captain fell), home {home}, p{seat} at {distance}, " +
                    $"{due.Survivors} survivor(s) {(due.WasActive ? "retired first (event 33)" : "already away")}");
            }
            _returnSeats[objectId] = seen;
            if (back == default || now - back >= SeatRespawnWindow)
                (done ??= []).Add(objectId);
        }
        if (done is null)
            return;
        foreach (var objectId in done)
        {
            _returnsDue.Remove(objectId);
            _returnSeats.Remove(objectId);
        }
    }

    /// <summary>A returned formation's home and the seat's player's distance to it (−1 when the object has no group).</summary>
    private (string Home, int Distance) SeatHomeDistance(ushort objectId, int seat)
    {
        foreach (var source in Rules.Sources)
            if (source.ObjectId == objectId)
            {
                var (x, z) = _positions[seat];
                return ($"{source.X}/{source.Z}",
                    (int)Math.Sqrt((double)(x - source.X) * (x - source.X) + (double)(z - source.Z) * (z - source.Z)));
            }
        return ("unknown", -1);
    }
}
