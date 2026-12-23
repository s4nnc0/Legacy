namespace Legacy.Server.Battle;

/// <summary>Log lines of the formations' returns (log only).</summary>
public sealed partial class ArenaMatch
{
    private const int RespawnLines = 150;
    private static readonly TimeSpan RespawnSummaryInterval = TimeSpan.FromSeconds(30);

    private readonly Dictionary<ushort, (DateTimeOffset Due, DateTimeOffset CaptainDown, int Survivors, bool WasActive)> _returnsDue = [];
    private int _respawnLines;
    private DateTimeOffset _respawnWindow;
    private int _windowReturns;
    private int _windowMaterialized;
    private double _windowDelay;

    /// <summary>A formation's return fell due (called by the NPC field inside the match lock).</summary>
    private void NoteReturnDue(ushort objectId, DateTimeOffset captainDown, DateTimeOffset due, int survivors, bool wasActive)
    {
        if (_returnsDue.Count < 1024)
            _returnsDue[objectId] = (due, captainDown, survivors, wasActive);
        _windowReturns++;
    }

    /// <summary>
    /// A captured base's old garrison never comes back: its waiting returns end, so a rebuilt group with the same object is not counted as
    /// a late return.
    /// </summary>
    private void ForgetReturns(ArenaNpcField.BaseCapture capture)
    {
        if (_returnsDue.Count == 0)
            return;
        foreach (var objectId in _returnsDue.Keys.ToArray())
            if (_npcs.TroopsBaseOf(objectId) == capture.Index)
                _returnsDue.Remove(objectId);
    }

    /// <summary>The event 29 of returned formations, and the 30-s summary.</summary>
    private void NoteRespawns(DateTimeOffset now, IReadOnlyList<ArenaNpcGroup> spawned)
    {
        if (ViewsOn) { NoteSeatRespawns(now); spawned = []; }
        foreach (var group in spawned)
        {
            if (!_returnsDue.Remove(group.Object.ObjectId, out var due))
                continue;
            var delay = (now - due.Due).TotalSeconds;
            _windowMaterialized++;
            _windowDelay += delay;
            if (_respawnLines++ >= RespawnLines)
                continue;
            var (nearest, distance) = NearestPlayer(group.Object.X, group.Object.Z);
            var source = _npcs.SourceOfRole(group.LeaderRole);
            AuthorityLine($"respawn: object {group.Object.ObjectId} proto {group.Object.Prototype} team {group.Object.Team}" +
                $"{(source is { Base: >= 0 } ? $" base {source.Base}" : "")}: event 29 +{delay:0.0} s after due " +
                $"(+{(now - due.CaptainDown).TotalSeconds:0.0} s after its captain fell), at {group.Object.X}/{group.Object.Z} " +
                $"(its home), nearest player p{nearest} at {distance}, {due.Survivors} survivor(s) " +
                $"{(due.WasActive ? "retired first (event 33)" : "already away")}, {_npcs.ActiveRoles} roles in use");
        }
        if (now - _respawnWindow < RespawnSummaryInterval)
            return;
        if (_windowReturns > 0 || _returnsDue.Count > 0)
            AuthorityLine($"respawn 30s: returns due {_windowReturns}, materialized {_windowMaterialized}" +
                $"{(_windowMaterialized > 0 ? $" (mean {_windowDelay / _windowMaterialized:0.0} s after due)" : "")}, waiting " +
                $"{_returnsDue.Count} (no player near its home or no free role), roles in use {_npcs.ActiveRoles}");
        _respawnWindow = now;
        _windowReturns = 0;
        _windowMaterialized = 0;
        _windowDelay = 0;
    }

    private (int Participant, int Distance) NearestPlayer(int x, int z)
    {
        var best = (-1, int.MaxValue);
        foreach (var participant in Participants)
        {
            if (_down[participant.Index] || _gone[participant.Index] || _seats[participant.Index] is not { Populated: true })
                continue;
            var (px, pz) = _positions[participant.Index];
            var distance = (int)Math.Sqrt((double)(px - x) * (px - x) + (double)(pz - z) * (pz - z));
            if (distance < best.Item2)
                best = (participant.Index, distance);
        }
        return best;
    }
}
