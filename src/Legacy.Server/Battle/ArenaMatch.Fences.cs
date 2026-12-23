using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static FenceTestingRule _fenceRule = FenceTestingRule.Solid;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseFenceRule(FenceTestingRule rule) => _fenceRule = rule;

    public static FenceTestingRule FenceRule => _fenceRule;

    /// <summary>Structure kind 16, "Fence".</summary>
    public const int BaseFenceKind = 0x10;

    public const ushort FenceHealth = 40;

    private const int FenceLines = 40;

    private readonly FenceTestingRule _fences = _fenceRule;
    private int _fenceTrace;

    /// <summary>A player's hit on a base structure: true when it was a fence under break (handled here).</summary>
    private bool FenceHit(int participant, ArenaParticipant player, BattleBaseStructure structure, Dictionary<long, List<byte[]>> outbound)
    {
        if (_fences != FenceTestingRule.Break || structure.Kind != BaseFenceKind)
            return false;
        var slot = structure.Slot;
        if (_sceneBroken[slot] || _npcs.OwnerOf(structure.Base) == player.Team + 1)
            return true;
        var damage = StructureHitDamage(participant);
        _sceneHealth[slot] = FenceHealth;
        AimAtObject(participant, slot, outbound);
        _sceneDamage[slot] = (ushort)Math.Min(FenceHealth, _sceneDamage[slot] + damage);
        var left = (ushort)(FenceHealth - _sceneDamage[slot]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), slot, left));
        if (left > 0)
            return true;
        _sceneBroken[slot] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), slot, player.Spawn.ObjectId));
        if (_fenceTrace++ < FenceLines)
            AuthorityLine($"p{participant} ({player.Name}) broke fence slot {slot} of base {structure.Base} (record {structure.Record}).");
        return true;
    }
}
