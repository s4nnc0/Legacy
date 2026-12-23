using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static MachineTestingRule _machineRule = MachineTestingRule.Solid;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseMachineRule(MachineTestingRule rule) =>
        _machineRule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.machines must be solid or break.");

    public static MachineTestingRule MachineRule => _machineRule;

    /// <summary>Structure kind 4, "Arbalest".</summary>
    public const int ArbalestKind = 4;

    /// <summary>Structure kind 6, "Siege Machine".</summary>
    public const int SiegeMachineKind = 6;

    /// <summary>Structure kind 7, "Hound".</summary>
    public const int HoundKind = 7;

    public const ushort MachineHealth = 500;

    private const int MachineLines = 40;

    private readonly MachineTestingRule _machines = _machineRule;
    private int _machineTrace;

    public static bool IsMachine(int kind) => kind is ArbalestKind or SiegeMachineKind or HoundKind;

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string MachineStartLine(MachineTestingRule rule) => $"Machines: {rule} (" + (rule == MachineTestingRule.Break
        ? $"base structures kind {ArbalestKind} Arbalest, {SiegeMachineKind} Siege Machine, {HoundKind} Hound: {MachineHealth} Life, " +
          "only the base's enemies (both teams at a neutral base); event 3 per hit, event 46 at 0, no drop; a capture of a " +
          "non-supply base rebuilds them, a supply base's stay broken"
        : "hits on the base machines are ignored") + ").";

    /// <summary>A player's hit on a base structure: true when it was a machine under break (handled here).</summary>
    private bool MachineHit(int participant, ArenaParticipant player, BattleBaseStructure structure, Dictionary<long, List<byte[]>> outbound)
    {
        if (_machines != MachineTestingRule.Break || !IsMachine(structure.Kind))
            return false;
        var slot = structure.Slot;
        if (_sceneBroken[slot] || _npcs.OwnerOf(structure.Base) == player.Team + 1)
            return true;
        var damage = StructureHitDamage(participant);
        _sceneHealth[slot] = MachineHealth;
        AimAtObject(participant, slot, outbound);
        _sceneDamage[slot] = (ushort)Math.Min(MachineHealth, _sceneDamage[slot] + damage);
        var left = (ushort)(MachineHealth - _sceneDamage[slot]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), slot, left));
        if (left > 0)
            return true;
        _sceneBroken[slot] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), slot, player.Spawn.ObjectId));
        if (_machineTrace++ < MachineLines)
            AuthorityLine($"p{participant} ({player.Name}) broke machine slot {slot} (kind {structure.Kind}) of base {structure.Base} " +
                $"(record {structure.Record}): no drop.");
        return true;
    }
}
