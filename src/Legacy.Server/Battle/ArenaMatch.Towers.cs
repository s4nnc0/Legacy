using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// The towers of a Tower base (type 3; Stronghold's neutral base 4, Stronghold 2's bases 5 and 6): base structures of kind 14 with the
/// client's own health 300.
/// </summary>
public sealed partial class ArenaMatch
{
    public const ushort TowerHealth = 300;

    /// <summary>Per base: its towers (counted once from the structures).</summary>
    private byte[]? _towersOf;

    private byte TowersOf(int baseIndex)
    {
        if (_towersOf is null)
        {
            _towersOf = new byte[CampaignMeleeLayouts.MaximumBases];
            foreach (var structure in _structures.Values)
                if (structure.Tower >= 0 && structure.Base < _towersOf.Length)
                    _towersOf[structure.Base]++;
        }
        return baseIndex >= 0 && baseIndex < _towersOf.Length ? _towersOf[baseIndex] : (byte)0;
    }

    private int TowersDownIn(int baseIndex)
    {
        var down = 0;
        foreach (var structure in _structures.Values)
            if (structure.Base == baseIndex && structure.Tower >= 0 && _sceneBroken[structure.Slot])
                down++;
        return down;
    }

    /// <summary>A player's hit on a tower; a tower of its own side's base, a fallen one or one outside a Tower base is ignored.</summary>
    private void TowerHit(int participant, ArenaParticipant player, BattleBaseStructure structure, Dictionary<long, List<byte[]>> outbound)
    {
        var slot = structure.Slot;
        if (structure.Base >= Rules.Bases.Count || Rules.Bases[structure.Base].Type != ArenaNpcField.TowerBaseType ||
            _sceneBroken[slot] || _npcs.OwnerOf(structure.Base) == player.Team + 1)
            return;
        var damage = StructureHitDamage(participant);
        _sceneHealth[slot] = TowerHealth;
        AimAtObject(participant, slot, outbound);
        _sceneDamage[slot] = (ushort)Math.Min(TowerHealth, _sceneDamage[slot] + damage);
        var left = (ushort)(TowerHealth - _sceneDamage[slot]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), slot, left));
        if (left > 0)
            return;
        _sceneBroken[slot] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), slot, player.Spawn.ObjectId));
        DefeatArchersOn(structure, outbound);
        var towers = TowersOf(structure.Base);
        var down = TowersDownIn(structure.Base);
        var meter = _npcs.TowerFell(structure.Base, down, towers, player.Team, _clock(), out var capture);
        ConsoleLog.Info($"Arena match {Id}: p{participant} ({player.Name}) felled tower {structure.Tower} (slot {slot}) of base " +
            $"{structure.Base}: {down} of {towers} down{(meter is { } moved ? $", meter {moved.Value}" : "")}{(capture is not null ? ", the base falls" : "")}.");
        if (meter is { } change)
            BroadcastMeter(change, outbound);
        if (capture is not null)
        {
            _occupied[participant]++;
            BroadcastCapture(capture, player.Spawn.ObjectId, $"p{participant} ({player.Name})", outbound);
        }
    }
}
