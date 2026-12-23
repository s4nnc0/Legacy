using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static WallTestingRule _wallRule = WallTestingRule.Solid;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseWallRule(WallTestingRule rule) =>
        _wallRule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.walls must be solid or break.");

    public static WallTestingRule WallRule => _wallRule;

    /// <summary>Scene kind 19, "Wall".</summary>
    public const int SceneWallKind = 19;

    public const ushort WallHealth = 400;

    private const int WallLines = 40;

    /// <summary>The first hits of a wall that get a line.</summary>
    private const int WallHitLines = 3;

    private readonly WallTestingRule _walls = _wallRule;
    private readonly byte[] _wallHitLines = new byte[BattleSceneObjects.MaximumObjects];
    private int _wallTrace;

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string WallStartLine(WallTestingRule rule) => $"Walls: {rule} (" + (rule == WallTestingRule.Break
        ? $"scene kind {SceneWallKind} 'Wall', {WallHealth} Life, both teams; event 3 per hit, event 46 at 0, no drop, no rebuild; " +
          "the clients reopen the NPC route gate"
        : "hits on walls are ignored") + ").";

    /// <summary>A player's hit on a 0300.bin object: true when it was a wall under break (handled here).</summary>
    private bool WallHit(int participant, ArenaParticipant player, BattleSceneObject target, Dictionary<long, List<byte[]>> outbound)
    {
        if (_walls != WallTestingRule.Break || target.Kind != SceneWallKind)
            return false;
        var index = target.Index;
        if (_sceneBroken[index])
            return true;
        var damage = StructureHitDamage(participant);
        _sceneHealth[index] = WallHealth;
        AimAtObject(participant, index, outbound);
        _sceneDamage[index] = (ushort)Math.Min(WallHealth, _sceneDamage[index] + damage);
        var left = (ushort)(WallHealth - _sceneDamage[index]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), index, left));
        if (left > 0)
        {
            if (_wallHitLines[index] < WallHitLines && _wallTrace < WallLines)
            {
                _wallHitLines[index]++;
                _wallTrace++;
                AuthorityLine($"p{participant} ({player.Name}) hit wall {index}: {left}/{WallHealth}.");
            }
            return true;
        }
        _sceneBroken[index] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), index, player.Spawn.ObjectId));
        if (_wallTrace++ < WallLines)
            AuthorityLine($"p{participant} ({player.Name}) broke wall {index} (kind {SceneWallKind}) at {target.ActionX}/{target.ActionZ}: " +
                "no drop; the clients reopen its NPC route gate.");
        return true;
    }
}
