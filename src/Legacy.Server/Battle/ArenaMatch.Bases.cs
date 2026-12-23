using System.Numerics;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// The base structures of a melee battle — the urns above all — and the Life recovery of a player inside its team's base.
/// </summary>
public sealed partial class ArenaMatch
{
    public const ushort UrnHealth = 150;
    public const int UrnsPerBase = 4;

    public const byte SupplyFallUrns = 0b0111;

    public static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(1);

    /// <summary>With four intact urns a player recovers its maximum Life / this many seconds.</summary>
    public const int RecoveryDivisor = 50;

    /// <summary>Base affinity 4 is Wind.</summary>
    public const int WindAffinity = 4;

    private readonly Dictionary<byte, BattleBaseStructure> _structures = [];
    private readonly byte[] _urnsBroken = new byte[CampaignMeleeLayouts.MaximumBases];
    private readonly byte[] _urnsKept = new byte[CampaignMeleeLayouts.MaximumBases];
    private readonly ushort[] _sceneHealth = new ushort[BattleSceneObjects.MaximumObjects];
    private readonly double[] _recoveryCredit = new double[ArenaBattleCodec.RoleCount];
    private readonly int[] _recoveringIn = Enumerable.Repeat(-1, ArenaBattleCodec.RoleCount).ToArray();
    private readonly int[] _recovered = new int[ArenaBattleCodec.RoleCount];
    private DateTimeOffset _nextRecovery;
    private int _structureTrace;

    /// <summary>The structures of this battle's bases, by slot (called once from the constructor).</summary>
    private void PlaceStructures()
    {
        if (Rules.Bases.Count == 0) return;
        foreach (var structure in BattleBaseStructures.Allocate(Rules.SceneObjects, Rules.Bases, Rules.Map))
            _structures[structure.Slot] = structure;
        if (_structures.Count == 0) return;
        var urns = _structures.Values.Where(item => item.Urn >= 0).GroupBy(item => item.Base)
            .Select(group => $"b{group.Key}: {group.Max(item => item.Slot)}-{group.Min(item => item.Slot)}");
        ConsoleLog.Info($"Arena match {Id}: {_structures.Count} base structures in slots {_structures.Keys.Min()}..255; " +
            $"urns [{string.Join(", ", urns)}].");
    }

    public BattleBaseStructure? StructureAt(byte slot) { lock (_gate) return _structures.GetValueOrDefault(slot); }

    public byte UrnsBrokenIn(int baseIndex) { lock (_gate) return _urnsBroken[baseIndex]; }

    public bool HasBaseFallen(int baseIndex) { lock (_gate) return _npcs.HasFallen(baseIndex); }

    /// <summary>A player's hit on a base structure (C2S event 19 on a slot the bases hold).</summary>
    private void StructureHit(int participant, ArenaParticipant player, BattleBaseStructure structure,
        Dictionary<long, List<byte[]>> outbound)
    {
        var slot = structure.Slot;
        if (_structureTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: scene hit from p{participant} on base structure {slot} (base {structure.Base}, " +
                $"kind {structure.Kind}, record {structure.Record}{(structure.Urn >= 0 ? $", urn {structure.Urn}" : "")}).");
        if (structure.Kind == BattleBaseStructures.TowerKind)
        {
            TowerHit(participant, player, structure, outbound);
            return;
        }
        if (FenceHit(participant, player, structure, outbound)) return;
        if (MachineHit(participant, player, structure, outbound)) return;
        if (structure.Kind != BattleBaseStructures.UrnKind || _sceneBroken[slot] ||
            _npcs.OwnerOf(structure.Base) == player.Team + 1)
            return;
        var damage = StructureHitDamage(participant);
        _sceneHealth[slot] = UrnHealth;
        AimAtObject(participant, slot, outbound);
        _sceneDamage[slot] = (ushort)Math.Min(UrnHealth, _sceneDamage[slot] + damage);
        var left = (ushort)(UrnHealth - _sceneDamage[slot]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), slot, left));
        if (left > 0) return;
        BreakUrn(structure, player.Spawn.ObjectId, outbound);
        ConsoleLog.Info($"Arena match {Id}: p{participant} ({player.Name}) broke urn {structure.Urn} (slot {slot}) of base " +
            $"{structure.Base}; its urns broken 0x{_urnsBroken[structure.Base]:X}.");
    }

    private void BreakUrn(BattleBaseStructure structure, ushort destroyer, Dictionary<long, List<byte[]>> outbound)
    {
        _sceneBroken[structure.Slot] = true;
        _urnsBroken[structure.Base] |= (byte)(1 << structure.Urn);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), structure.Slot, destroyer));
    }

    /// <summary>After event 6: the supply fall's urns, or the rebuild of a taken base.</summary>
    private void AfterCapture(ArenaNpcField.BaseCapture capture, ushort capturer, Dictionary<long, List<byte[]>> outbound)
    {
        if (capture.Index >= Rules.Bases.Count) return;
        var taken = Rules.Bases[capture.Index];
        if (taken.IsSupply)
        {
            var loser = taken.Owner;
            _supplyFallenOf[loser] = true;
            var broken = new List<string>();
            foreach (var other in Rules.Bases.Where(item => item.Index != taken.Index && item.Type is >= 1 and <= 6 && !item.IsSupply &&
                         _npcs.OwnerOf(item.Index) == loser))
            {
                foreach (var urn in _structures.Values.Where(item => item.Base == other.Index && item.Urn >= 0 &&
                             (SupplyFallUrns & (1 << item.Urn)) != 0 && !_sceneBroken[item.Slot]))
                {
                    BreakUrn(urn, capturer, outbound);
                    broken.Add(urn.Slot.ToString());
                }
                _urnsBroken[other.Index] |= SupplyFallUrns;
                _urnsKept[other.Index] |= SupplyFallUrns;
            }
            ConsoleLog.Info($"Arena match {Id}: supply base {taken.Index} of owner {loser} fell: urns 0-2 of its side's bases broken " +
                $"and kept (table 18 #656), event 46 for slots [{string.Join(", ", broken)}].");
            return;
        }
        foreach (var structure in _structures.Values.Where(item => item.Base == taken.Index))
        {
            if (structure.Urn >= 0 && (_urnsKept[taken.Index] & (1 << structure.Urn)) != 0)
                continue;
            _sceneBroken[structure.Slot] = false;
            _sceneDamage[structure.Slot] = 0;
        }
        _urnsBroken[taken.Index] = _urnsKept[taken.Index];
    }

    /// <summary>Life recovery of the players standing in a base of their team (event 37 to every client).</summary>
    private void RecoverInBases(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (HealsInBasesRetail(now, outbound)) return;
        if (now < _nextRecovery || Rules.Bases.Count == 0) return;
        var seconds = _nextRecovery == default ? 1 : Math.Max(1, (now - _nextRecovery + RecoveryInterval).TotalSeconds);
        _nextRecovery = now + RecoveryInterval;
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            var seat = _seats[p];
            var home = seat is { Populated: true, Connected: true } && !_down[p] && !_gone[p] ? HomeBaseOf(participant) : null;
            var intact = home is null ? 0 : UrnsPerBase - BitOperations.PopCount(_urnsBroken[home.Index]);
            if (home is null || intact <= 0 || _health[p] >= _maximum[p])
            {
                if (_recoveringIn[p] >= 0)
                    ConsoleLog.Info($"Arena match {Id}: p{p} stopped recovering in base {_recoveringIn[p]}: Life {_health[p]}/{_maximum[p]}, " +
                        $"+{_recovered[p]} Life.");
                _recoveringIn[p] = -1;
                _recoveryCredit[p] = 0;
                _recovered[p] = 0;
                continue;
            }
            var rate = (double)_maximum[p] * intact / UrnsPerBase / RecoveryDivisor * RecoveryFactorOf(home) * AssistOf(p);
            if (_recoveringIn[p] != home.Index)
            {
                _recoveringIn[p] = home.Index;
                ConsoleLog.Info($"Arena match {Id}: p{p} recovers in base {home.Index} (owner {_npcs.OwnerOf(home.Index)}, {intact} of 4 urns, " +
                    $"element {BaseElement(home.Index)}{(home.IsSupply ? ", supply" : "")}, tier {Tier}, x{RecoveryFactorOf(home)}): {rate:0.00} Life/s.");
            }
            _recoveryCredit[p] += rate * seconds;
            var whole = (int)_recoveryCredit[p];
            if (whole <= 0) continue;
            _recoveryCredit[p] -= whole;
            var before = _health[p];
            _health[p] = (ushort)Math.Min(_maximum[p], _health[p] + whole);
            _recovered[p] += _health[p] - before;
            foreach (var other in PopulatedSeats(-1))
                Queue(outbound, other.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(other.Participant, p), _health[p]));
        }
        RecoverNpcsInBases(seconds, outbound);
    }

    private readonly double[] _npcRecoveryCredit = new double[NpcIds.Capacity];

    /// <summary>The NPCs of a team standing in a base of their team recover as its players do.</summary>
    private void RecoverNpcsInBases(double seconds, Dictionary<long, List<byte[]>> outbound)
    {
        // The heals of a second share packets of 40 events (each seat names the ids by its view).
        var healed = new List<(ushort Id, ushort Shown)>();
        for (var role = (int)NpcIds.First; role < _npcs.Capacity; role++)
        {
            var npc = (ushort)role;
            var team = _npcs.TeamOf(npc);
            if (team is < 0 or > 1 || !_npcPlaced[npc] || _npcs.HealthOf(npc) == 0 || _npcs.HealthOf(npc) >= _npcs.MaximumOf(npc))
            {
                _npcRecoveryCredit[npc] = 0;
                continue;
            }
            var (x, z) = _npcPlaces[npc];
            var home = BaseAtCell(x / 2500, z / 2500);
            if (home is null || home.IsFake || _npcs.OwnerOf(home.Index) != team + 1 || home.IsSupply && _npcs.HasFallen(home.Index))
                continue;
            var intact = UrnsPerBase - BitOperations.PopCount(_urnsBroken[home.Index]);
            if (intact <= 0) continue;
            _npcRecoveryCredit[npc] += (double)_npcs.MaximumOf(npc) * intact / UrnsPerBase / RecoveryDivisor *
                NpcRecoveryFactorOf(home) * seconds;
            var whole = (int)_npcRecoveryCredit[npc];
            if (whole <= 0) continue;
            _npcRecoveryCredit[npc] -= whole;
            if (!_npcs.TryHeal(npc, whole, out var health))
                continue;
            healed.Add((npc, ShownLife(npc, health)));
        }
        QueueNpcLives(healed, outbound);
    }

    /// <summary>The base whose cell the player stands in, when it is its team's and can heal.</summary>
    private CampaignMeleeBase? HomeBaseOf(ArenaParticipant participant)
    {
        var (x, z) = _positions[participant.Index];
        var cellX = x / 50;
        var cellZ = z / 50;
        var home = BaseAtCell(cellX, cellZ);
        if (home is null || home.IsFake || _npcs.OwnerOf(home.Index) != participant.Team + 1 ||
            home.IsSupply && _npcs.HasFallen(home.Index))
            return null;
        return home;
    }
}
