using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>A log line for an NPC that stands still while its path goal is far: the owner's C2S event 25 carries both.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// A goal farther than this (action units, world / 2) counts as "going somewhere"; a squad holding its formation keeps goals 300–350
    /// away.
    /// </summary>
    public const int StuckGoalDistance = 600;

    /// <summary>Less movement than this (action units) since the last report counts as standing.</summary>
    public const int StuckStep = 12;

    public static readonly TimeSpan StuckTime = TimeSpan.FromSeconds(4);

    private const int StuckLines = 60;

    private readonly (int X, int Z)[] _stuckAt = new (int X, int Z)[NpcIds.Capacity];
    private readonly DateTimeOffset[] _stuckSince = new DateTimeOffset[NpcIds.Capacity];
    private readonly bool[] _stuckLogged = new bool[NpcIds.Capacity];
    private int _stuckTrace;

    private void WatchStuck(ushort role, int x, int z, int goalX, int goalZ, DateTimeOffset now)
    {
        if (role >= _stuckAt.Length) return;
        var goal = (long)(goalX - x) * (goalX - x) + (long)(goalZ - z) * (goalZ - z);
        var step = (long)(x - _stuckAt[role].X) * (x - _stuckAt[role].X) + (long)(z - _stuckAt[role].Z) * (z - _stuckAt[role].Z);
        if (goal < (long)StuckGoalDistance * StuckGoalDistance || step > (long)StuckStep * StuckStep ||
            _stuckSince[role] == default)
        {
            _stuckAt[role] = (x, z);
            _stuckSince[role] = now;
            _stuckLogged[role] = false;
            return;
        }
        if (_stuckLogged[role] || now - _stuckSince[role] < StuckTime || _stuckTrace >= StuckLines)
            return;
        _stuckLogged[role] = true;
        _stuckTrace++;
        var nearest = Rules.SceneObjects
            .Select(item => (Item: item, Square: (long)(item.ActionX - x) * (item.ActionX - x) + (long)(item.ActionZ - z) * (item.ActionZ - z)))
            .OrderBy(item => item.Square).FirstOrDefault();
        var near = nearest.Item is { } found
            ? $"nearest scene object {found.Index} kind {found.Kind} at {found.ActionX}/{found.ActionZ} ({Math.Sqrt(nearest.Square):0} away" +
              $"{(_sceneBroken[found.Index] ? ", broken" : "")})"
            : "no scene object";
        ConsoleLog.Info($"Arena match {Id}: NPC role {role} (team {_npcs.TeamOf(role)}, owner p{_npcOwner[role]}) stands at {x}/{z} " +
            $"for {(now - _stuckSince[role]).TotalSeconds:0} s with its goal at {goalX}/{goalZ} " +
            $"({Math.Sqrt(goal):0} away); {near}.");
    }
}
