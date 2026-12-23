using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    /// <summary>A tower's Life.</summary>
    internal const ushort TowerLife = 300;

    private BattleBaseStructure[] _towers = [];
    private int[] _towerTarget = [];
    private ushort[] _towerLife = [];
    private bool[] _towerDown = [];
    private ushort[] _towerGroup = [];
    private readonly HashSet<ushort> _courtyardGroupsDown = [];
    private ushort _aimedTower = QuestBattleCodec.NoSceneTarget;
    private ushort _siegeWeapon;
    private SiegeTestingRule _siegeRule = SiegeTestingRule.Flat;

    /// <summary>The towers of this battle's target bases in the client's slots.</summary>
    internal IReadOnlyList<BattleBaseStructure> CourtyardTowerSlots => _towers;

    /// <summary>Each tower's Life as the server keeps it (by index of <see cref="CourtyardTowerSlots"/>).</summary>
    internal IReadOnlyList<ushort> CourtyardTowerLife => _towerLife;

    /// <summary>The archer group (its authored object) on each tower's cell, 0 for none.</summary>
    internal IReadOnlyList<ushort> CourtyardTowerGroups => _towerGroup;

    /// <summary>The garrison groups that fell with their tower (never fielded again).</summary>
    internal IReadOnlyCollection<ushort> CourtyardGroupsDown => _courtyardGroupsDown;

    /// <summary>The tower the player's panel shows by the server's view (0x100 none).</summary>
    internal ushort CourtyardAimedTower => _aimedTower;

    /// <summary>The counted hits on towers.</summary>
    internal int CourtyardTowerHits { get; private set; }

    /// <summary>
    /// The constructor's part for a Courtyard battle with tower bases: its towers from <see cref="CourtyardTowers.Of"/>, each at 300, the
    /// archer group nearest its cell.
    /// </summary>
    private void CourtyardTowerState(CourtyardQuestCapf.Battle courtyard)
    {
        var towers = new List<BattleBaseStructure>();
        var targets = new List<int>();
        var groups = new List<ushort>();
        foreach (var structure in CourtyardTowers.Of(courtyard.Row.Task))
        {
            var target = Array.FindIndex(courtyard.Targets, item => item.Place == structure.Base && item.Type == CourtyardTowers.TowerBaseType);
            if (structure.Kind != BattleBaseStructures.TowerKind || target < 0)
                continue;
            towers.Add(structure);
            targets.Add(target);
            groups.Add(ArcherGroupOn(courtyard.Targets[target], structure));
        }
        _towers = [.. towers];
        _towerTarget = [.. targets];
        _towerGroup = [.. groups];
        _towerLife = Enumerable.Repeat(TowerLife, _towers.Length).ToArray();
        _towerDown = new bool[_towers.Length];
    }

    private static ushort ArcherGroupOn(CourtyardQuestCapf.Target target, BattleBaseStructure tower)
    {
        var (x, z) = (tower.ActionX / QuestBattleCodec.WorldPerCapf, tower.ActionZ / QuestBattleCodec.WorldPerCapf);
        ushort best = 0;
        var bestDistance = int.MaxValue;
        for (var member = 0; member < target.Garrison.Length; member++)
        {
            if (QuestBaseCapture.RoleOf(target.Type, member) != CampaignUnitRole.TowerGuard)
                continue;
            var unit = target.Garrison[member];
            var distance = (unit.X - x) * (unit.X - x) + (unit.Z - z) * (unit.Z - z);
            if (distance < bestDistance)
                (best, bestDistance) = (unit.Object, distance);
        }
        return bestDistance <= CourtyardQuestCapf.GarrisonNear * CourtyardQuestCapf.GarrisonNear ? best : (ushort)0;
    }

    /// <summary>
    /// The bootstrap's part: the weapon and the siege rule of the hits on towers (the temper record from <see cref="UseFlaskRing"/>).
    /// </summary>
    internal void UseCourtyardSiege(ushort weapon, SiegeTestingRule rule)
    {
        _siegeWeapon = weapon;
        _siegeRule = rule;
    }

    /// <summary>The Life a counted hit takes from a tower now.</summary>
    internal int CourtyardTowerDamage()
    {
        if (_siegeRule != SiegeTestingRule.Formula || !BattleWeaponStats.TryGetSiege(_siegeWeapon, out var damage, out var tenths))
            return ArenaMatch.StructureDamage;
        // The flask's Damage levels (type 13, cap = the record's DamageCap) as the PvP TemperBonus: level × the record's gain.
        damage += StatLevelOf(TemperStat.Damage) * _flaskTemper.GainOf(TemperStat.Damage);
        tenths += _flaskTemper.DamageCap;
        return Math.Clamp(BattleSiegeDamage.PerHit(damage, tenths), 1, TowerLife);
    }

    /// <summary>C2S event 19 in a Courtyard battle: a hit of the player on a standing tower of a target base not taken.</summary>
    private bool CourtyardSceneHit(byte role, byte sceneObject, int sequence, List<byte[]> packets)
    {
        if (!_begun || Terminal || Ending != QuestEnding.None || role != TutorialStageCodec.PlayerRole || _fellAt is not null)
            return false;
        var tower = Array.FindIndex(_towers, item => item.Slot == sceneObject);
        if (tower < 0 || _towerDown[tower] || _courtyardTaken[_towerTarget[tower]])
            return false;
        if (_aimedTower != sceneObject)
        {
            _aimedTower = sceneObject;
            packets.Add(QuestBattleCodec.BuildSceneTarget(sequence, sceneObject));
        }
        var life = (ushort)Math.Max(0, _towerLife[tower] - CourtyardTowerDamage());
        _towerLife[tower] = life;
        CourtyardTowerHits++;
        packets.Add(QuestBattleCodec.BuildSceneHealth(sequence, sceneObject, life));
        if (life > 0)
            return true;
        _towerDown[tower] = true;
        _aimedTower = QuestBattleCodec.NoSceneTarget;
        packets.Add(BuildSceneBreak(sequence, sceneObject, _courtyard!.Player.Object));
        var index = _towerTarget[tower];
        CourtyardTowerGuardsFall(_towerGroup[tower], sequence, packets);
        var item = _courtyard.Targets[index];
        var fallen = ++_courtyardFallen[index];
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): tower {sceneObject} of base {item.Place} down at {Elapsed.TotalSeconds:0.0} s " +
            $"({fallen} of {CourtyardTowers.TowersPerBase}, {CourtyardTowerHits} hits), archers {_towerGroup[tower]}.");
        if (!QuestBaseCapture.TryOf(item.Type, out var rule) || rule.Kind != QuestBaseCapture.Counts.Structures)
            return true;
        if (rule.Falls(fallen))
        {
            CourtyardBaseFalls(index, sequence, packets);
            CourtyardTowersForgotten(index);
            return true;
        }
        var meter = rule.Meter(fallen);
        if (meter != _courtyardMeter[index])
        {
            _courtyardMeter[index] = meter;
            packets.Add(QuestBattleCodec.BuildBaseMeter(sequence, item.Place, meter));
        }
        return true;
    }

    /// <summary>The archer group <paramref name="group"/> falls with its tower.</summary>
    private void CourtyardTowerGuardsFall(ushort group, int sequence, List<byte[]> packets)
    {
        if (group == 0)
            return;
        _courtyardGroupsDown.Add(group);
        _courtyardPending.RemoveAll(unit => unit.Object == group);
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
        {
            if (_roleState[role] != RoleFielded || _objectOf[role] != group)
                continue;
            packets.Add(TutorialStageCodec.BuildHealth(sequence, role, 0, maximumRole: 127));
            packets.Add(TutorialStageCodec.BuildDefeat(sequence, role, maximumRole: CommanderRole));
            _life[role] = 0;
            _roleState[role] = RoleFallen;
            _standing--;
        }
    }

    /// <summary>
    /// After base <paramref name="index"/>'s capture: its towers' damage and the aimed tower on it are forgotten (the client rebuilt them).
    /// </summary>
    private void CourtyardTowersForgotten(int index)
    {
        for (var tower = 0; tower < _towers.Length; tower++)
        {
            if (_towerTarget[tower] != index)
                continue;
            _towerLife[tower] = TowerLife;
            if (_aimedTower == _towers[tower].Slot)
                _aimedTower = QuestBattleCodec.NoSceneTarget;
        }
    }

    /// <summary>
    /// The aimed tower is reset with event 56 = 0x100 (after the player's return, after a hit on an NPC) when one is aimed.
    /// </summary>
    private void CourtyardAimOff(int sequence, List<byte[]> packets)
    {
        if (_aimedTower == QuestBattleCodec.NoSceneTarget)
            return;
        _aimedTower = QuestBattleCodec.NoSceneTarget;
        packets.Add(QuestBattleCodec.BuildSceneTarget(sequence, QuestBattleCodec.NoSceneTarget));
    }
}
