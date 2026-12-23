using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The target panel under the Conditions (portrait, name, unit text, Life bar) and the Musou a player gains when hit.</summary>
public sealed partial class ArenaMatch
{
    public const byte NoActorTarget = 0x80;
    public const ushort NoSceneTarget = 0x100;

    private readonly byte[] _target = Enumerable.Repeat(NoActorTarget, ArenaBattleCodec.RoleCount).ToArray();
    private readonly ushort[] _sceneTarget = Enumerable.Repeat(NoSceneTarget, ArenaBattleCodec.RoleCount).ToArray();

    /// <summary>
    /// Under the views: the world id of the NPC each panel shows (its role is the seat's own, and comes free with the id).
    /// </summary>
    private readonly ushort[] _targetWorld = Enumerable.Repeat(NoObject, ArenaBattleCodec.RoleCount).ToArray();
    private int _targetTrace;

    public byte TargetOf(int participant) { lock (_gate) return _target[participant]; }

    public ushort? MusouOf(int participant) { lock (_gate) return _seats[participant]?.Musou?.Value; }

    /// <summary>The reporter's own hit on a living enemy actor (its role in the reporter's projection).</summary>
    private void AimAt(int reporter, byte role, ArenaBattleCodec.Events own, ushort worldId = NoObject)
    {
        if (_seats[reporter] is not { Populated: true } || _down[reporter] || role >= NoActorTarget)
            return;
        if (_target[reporter] == role && (!ViewsOn || _targetWorld[reporter] == worldId) && _sceneTarget[reporter] == NoSceneTarget)
            return;
        _targetWorld[reporter] = worldId;
        if (_sceneTarget[reporter] != NoSceneTarget)
        {
            ArenaBattleCodec.SceneTarget(own, NoSceneTarget);
            _sceneTarget[reporter] = NoSceneTarget;
        }
        ArenaBattleCodec.Target(own, role);
        _target[reporter] = role;
        if (_targetTrace++ < 40)
            ConsoleLog.Info($"Arena match {Id}: p{reporter} targets role {role} (event 2).");
    }

    /// <summary>The reporter's hit on a structure or turret makes it the target.</summary>
    private void AimAtObject(int participant, byte sceneObject, Dictionary<long, List<byte[]>> outbound)
    {
        if (_seats[participant] is not { Populated: true } || _down[participant] || _sceneTarget[participant] == sceneObject)
            return;
        _sceneTarget[participant] = sceneObject;
        Queue(outbound, participant, ArenaBattleCodec.SceneTarget(new ArenaBattleCodec.Events(), sceneObject));
    }

    /// <summary>Released NPC ids leave the panels that showed them (each panel holds its seat's role).</summary>
    private void ForgetTargets(IReadOnlyCollection<ushort> roles, Dictionary<long, List<byte[]>> outbound)
    {
        if (roles.Count == 0) return;
        foreach (var seat in PopulatedSeats(-1))
        {
            if (_target[seat.Participant] == NoActorTarget || (ViewsOn ? !roles.Contains(_targetWorld[seat.Participant])
                    : !ViewOf(seat.Participant).Locals(roles).Contains(_target[seat.Participant])) ||
                _down[seat.Participant])
                continue;
            _target[seat.Participant] = NoActorTarget;
            Queue(outbound, seat.Participant, ArenaBattleCodec.Target(new ArenaBattleCodec.Events(), NoActorTarget));
        }
    }

    /// <summary>Event 38 to the victim (role 0) after a hit it took, unless it fell.</summary>
    private void GainMusouFromDamage(int victim, int lifeLost, ArenaBattleCodec.Events events)
    {
        // A vorpal hit takes Musou from the struck player instead (ArenaMatch.Vorpal.cs).
        if (_vorpal is { } vorpal && vorpal.Victim == victim)
            return;
        if (_seats[victim] is not { Musou: { } gauge } || !gauge.GainForDamageTaken(lifeLost, _maximum[victim]))
            return;
        ArenaBattleCodec.Musou(events, 0, gauge.Value);
    }
}
