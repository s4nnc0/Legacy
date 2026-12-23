namespace Legacy.Server.Battle;

/// <summary>How a Campaign battle ended: the 64:02 code (<see cref="CampaignBattleCodec.BuildOutcome"/>).</summary>
public enum CampaignBattleOutcome : byte
{
    Victory = 1,
    Defeat = 2,
    Draw = 5,
    JudgedVictory = 14,
    JudgedDefeat = 15,
}

/// <summary>The server side of a Campaign battle.</summary>
internal sealed partial class CampaignBattleRuntime
{
    public const ushort ParticipantHealth = TutorialStageCodec.InitialHealth;

    /// <summary>The objective stays on screen this long.</summary>
    public static readonly TimeSpan ObjectiveDisplay = TimeSpan.FromSeconds(5);

    /// <summary>The tutorial prototype's damage: 400 from the player, 120 from an NPC.</summary>
    public const ushort PlayerDamage = 400;
    public const ushort OfficerDamage = 120;

    /// <summary>Streaming distances in authored units (a base cell is 50).</summary>
    public const int ActivationRadius = 160;
    public const int RetirementRadius = 240;
    public const int SoldierActivationRadius = 100;
    public const int SoldierRetirementRadius = 150;
    public static readonly TimeSpan StreamInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan EngagementHold = TimeSpan.FromSeconds(10);

    /// <summary>A retired role waits this long before event 29 takes it again (the client's event 17 answer).</summary>
    public static readonly TimeSpan RoleQuarantine = TimeSpan.FromSeconds(2);

    /// <summary>A troops base falls after 100 of its troops (table 18, 654); a beaten squad returns after 20 s.</summary>
    public const int TroopQuota = 100;
    public static readonly TimeSpan TroopReturn = TimeSpan.FromSeconds(20);

    public const int CaptainRoll = 5;
    public const int CaptainFlasks = 3;
    public const int CaptainBuns = 1;

    public const byte FlaskKind = CampaignFlaskRing.FlaskKind;

    /// <summary>Kind 18 (class 1, the first food class): 50 Life.</summary>
    public const byte BunKind = 18;
    public const ushort BunLife = 50;

    public static readonly TimeSpan ItemLifetime = TimeSpan.FromSeconds(60);
    public const int ItemSlots = 64;

    /// <summary>
    /// How far a pickup may be reported from its item, in action units (half the world coordinate, 50 per authored unit): the client itself
    /// only reports an item it touches.
    /// </summary>
    public const int PickupReach = 500;

    private sealed class Group(CampaignNpcSource source)
    {
        public CampaignNpcSource Source { get; } = source;
        public bool[] Alive { get; } = Enumerable.Repeat(true, source.GroupSize).ToArray();
        public byte[] Roles { get; } = new byte[source.GroupSize];
        public bool Active { get; set; }
        public bool Defeated { get; set; }
        public bool LeaderDown { get; set; }
        public TimeSpan LastFight { get; set; } = TimeSpan.FromDays(-1);
        public TimeSpan ReturnAt { get; set; }
        public TimeSpan? CaptainDownAt { get; set; }
        public bool NeedsRearm { get; set; }
        public int X { get; set; } = source.X;
        public int Z { get; set; } = source.Z;
        public int Leader => Source.GroupSize - 1;
        public bool IsSoldier => Source.Role == CampaignUnitRole.Soldier;
        public int Priority => Source.Role switch
        {
            CampaignUnitRole.Soldier => 2,
            CampaignUnitRole.Commander => 1,
            _ => 0,
        };
    }

    private sealed class BaseState(Game.CampaignMeleeBase definition)
    {
        public Game.CampaignMeleeBase Definition { get; } = definition;
        public byte Owner { get; set; } = definition.Owner;
        public bool Fallen { get; set; }
        public int TroopKnockouts { get; set; }
        public int SupplyOfficersDown { get; set; }
    }

    private readonly List<Group> _groups;
    private readonly BaseState[] _bases;
    private readonly Group?[] _roleGroup = new Group?[128];
    private readonly int[] _roleMember = new int[128];
    private readonly ushort[] _health = new ushort[128];
    private readonly bool[] _roleDead = new bool[128];
    private readonly (Group? Group, TimeSpan At)[] _majorFell = new (Group?, TimeSpan)[128];
    private readonly TimeSpan[] _roleFreeAt = new TimeSpan[128];
    private bool _objectiveCleared;
    private bool _populated;
    private TimeSpan _now;
    private TimeSpan _lastStream = TimeSpan.MinValue;
    private int _traced;
    private readonly Random _random;
    private readonly int[] _roleX = new int[128];
    private readonly int[] _roleZ = new int[128];
    private readonly bool[] _rolePlaced = new bool[128];
    private readonly byte[] _itemKind = new byte[ItemSlots];
    private readonly TimeSpan[] _itemAt = new TimeSpan[ItemSlots];
    private readonly int[] _itemX = new int[ItemSlots];
    private readonly int[] _itemZ = new int[ItemSlots];
    private int _nextItem;
    private int _flaskColour;
    private int _attackLevel;
    private int _weaponLayout;

    public CampaignBattleRuntime(CampaignBattlePlan plan, Random? random = null)
    {
        Plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _random = random ?? Random.Shared;
        _groups = plan.Sources.Select(source => new Group(source)).ToList();
        _bases = plan.Bases.Select(item => new BaseState(item)).ToArray();
        _health[0] = ParticipantHealth;
        PlayerX = plan.Player.X;
        PlayerZ = plan.Player.Z;
    }

    /// <summary>The flasks the player holds.</summary>
    public int Flasks { get; private set; }
    public int FlasksCollected { get; private set; }
    public int FlaskUpgrades { get; private set; }
    public int BunsEaten { get; private set; }
    public int ItemsDropped { get; private set; }

    /// <summary>Bases the player's own K.O.s took (Results "Occupy").</summary>
    public int BasesCaptured { get; private set; }

    /// <summary>Named enemy officers (officer and supply officer leaders) the player defeated (Results "Commanders Defeated").</summary>
    public int OfficersDefeated { get; private set; }

    /// <summary>testing.spirits campaign: the enemy general that fell, by any hand; 0 while none did (SpiritCampaign.cs).</summary>
    public int EnemyGeneralDown { get; private set; }

    /// <summary>The ring layout of the player's weapon (<see cref="CampaignFlaskRing.LayoutOf(ushort)"/>).</summary>
    public void UseWeapon(ushort weaponId) => _weaponLayout = CampaignFlaskRing.LayoutOf(weaponId);

    /// <summary>The kind of the item in a slot, 0 when the slot is empty.</summary>
    public byte ItemIn(int slot) => slot is >= 0 and < ItemSlots ? _itemKind[slot] : (byte)0;

    public CampaignBattlePlan Plan { get; }
    public ushort KnockoutCount { get; private set; }
    public int AppliedHits { get; private set; }
    public int PlayerX { get; private set; }
    public int PlayerZ { get; private set; }
    public CampaignBattleOutcome? Outcome { get; private set; }
    public int ActiveGroups => _groups.Count(group => group.Active);
    public int ActiveRoles => _roleGroup.Count(group => group is not null);

    /// <summary>Wire owner of a base now (1 team 0, 2 team 1, 3 neutral).</summary>
    public byte OwnerOf(int baseIndex) => _bases[baseIndex].Owner;
    public bool HasFallen(int baseIndex) => _bases[baseIndex].Fallen;
    public int TroopKnockoutsOf(int baseIndex) => _bases[baseIndex].TroopKnockouts;

    public int TeamOf(byte role) =>
        role == 0 ? 0 : role < _roleGroup.Length && _roleGroup[role] is { } group ? group.Source.Team : -1;

    /// <summary>The battle's time at the last poll (every answer to the client ends with one).</summary>
    internal TimeSpan BattleTime => _now;

    public ushort HealthOf(byte role) => role < _health.Length ? _health[role] : (ushort)0;

    internal ushort AddPlayerLife(int amount)
    {
        if (amount > 0 && _health[0] > 0)
            _health[0] = (ushort)Math.Min(ParticipantHealth, _health[0] + amount);
        return _health[0];
    }

    /// <summary>The roles an object's members hold now, in member order (the leader last; 0 = none).</summary>
    public IReadOnlyList<byte> RolesOf(ushort objectId) =>
        _groups.FirstOrDefault(group => group.Source.ObjectId == objectId)?.Roles ?? [];

    /// <summary>The source whose member holds this role, or null.</summary>
    public CampaignNpcSource? SourceOf(byte role) => role < _roleGroup.Length ? _roleGroup[role]?.Source : null;

    /// <summary>Bounded trace: the first 200 reported hits, applied or not.</summary>
    public bool ReportTrace() => ++_traced <= 200;

    public IReadOnlyList<byte[]> BuildPopulation(int sequence)
    {
        _populated = true;
        var spawned = Activate(sequence, []);
        _lastStream = _now;
        // testing.spirits campaign: event 15 for each general, before the player's event 32; the population itself without one.
        return SpiritCampaign.WithRearms(sequence, Plan, CampaignBattleCodec.BuildPopulation(sequence, Plan, spawned));
    }

    /// <summary>The motion the client reports for a role (events 10/11/12: x and z at 50 per authored unit).</summary>
    public void ObserveMotion(byte role, ushort x, ushort z)
    {
        if (role < _roleX.Length)
        {
            _roleX[role] = x;
            _roleZ[role] = z;
            _rolePlaced[role] = true;
        }
        if (role == 0)
        {
            PlayerX = x / 50;
            PlayerZ = z / 50;
        }
        else if (role < _roleGroup.Length && _roleGroup[role] is { } group)
        {
            group.X = x / 50;
            group.Z = z / 50;
        }
    }

    /// <summary>Client event 18: the player stepped onto an item.</summary>
    public bool TryPickup(byte role, byte slot, ushort x, ushort z, int sequence, List<byte[]> responses)
    {
        // The client reports the role of its own actor; the participants hold the roles below the NPC range.
        if (Outcome is not null || role >= CampaignNpcPlanner.FirstNpcRole || slot >= ItemSlots || _itemKind[slot] == 0 ||
            Math.Abs(x - _itemX[slot]) > PickupReach || Math.Abs(z - _itemZ[slot]) > PickupReach)
            return false;
        var kind = _itemKind[slot];
        _itemKind[slot] = 0;
        // testing.progression retail: a chest pickup is counted (Scenario/CampaignRetailItems.cs), no cap in a Melee.
        if (Legacy.Server.Configuration.ProgressionRules.Retail && !Scenario.CampaignRetailItems.Picked(this, slot, kind)) return false;
        responses.Add(CampaignBattleCodec.BuildItemPickup(sequence, slot, role));
        if (kind == FlaskKind)
        {
            Flasks = Math.Min(CampaignFlaskRing.MaximumFlasks, Flasks + 1);
            _flaskColour = slot % 3;
            FlasksCollected++;
        }
        else if (kind == BunKind)
        {
            // testing.campaignDamage retail: the 50 on the client's own scale (Scenario/CampaignRetailDamage.TestPeriod.cs).
            if (CampaignDamage.On && Scenario.CampaignRetailDamage.TryHeal(this, _health[0], BunLife, out var healed)) _health[0] = healed; else
            _health[0] = (ushort)Math.Min(ParticipantHealth, _health[0] + BunLife);
            BunsEaten++;
        }
        return true;
    }

    /// <summary>
    /// Client event 1 (the Flask Upgrade key): event 1 back with the type the ring points at; the client applies it and empties its ring.
    /// </summary>
    public byte TryFlaskUpgrade(int sequence, List<byte[]> responses)
    {
        if (Outcome is not null || Flasks == 0)
            return 0;
        var type = CampaignFlaskRing.TypeAt(_weaponLayout, Flasks, _flaskColour, _attackLevel);
        if (type == 7)
            _attackLevel = Math.Min(3, _attackLevel + 1);
        // testing.campaignDamage retail: the timers the client counts in a hit's stats (Scenario/CampaignRetailDamage.Upgrades.cs).
        if (CampaignDamage.On) Scenario.CampaignRetailDamage.Upgraded(this, type, Flasks);
        Flasks = 0;
        FlaskUpgrades++;
        responses.Add(CampaignBattleCodec.BuildFlaskUpgrade(sequence, 0, type));
        return type;
    }

    /// <summary>The drop of one K.O. by the player (see <see cref="CaptainRoll"/>), at the fallen actor's last reported place.</summary>
    private void Drop(byte role, Group? group, int sequence, List<byte[]> responses)
    {
        if (group is null || _roleMember[role] != group.Leader)
            return;
        var kind = (byte)0;
        var buns = 0;
        switch (group.Source.Role)
        {
            case CampaignUnitRole.Soldier:
                var roll = _random.Next(CaptainRoll);
                kind = roll < CaptainFlasks ? FlaskKind : roll < CaptainFlasks + CaptainBuns ? BunKind : (byte)0;
                break;
            case CampaignUnitRole.Field:
                buns = 2;
                break;
            case CampaignUnitRole.SupplyOfficer when group.Source.Base >= 0 && group.Source.Base < _bases.Length:
                if (++_bases[group.Source.Base].SupplyOfficersDown == 2)
                    buns = 2;
                break;
        }
        // testing.progression retail: the retail PvE table: a captain outside the bases 25 / 1 / 4 of 30, a field officer its chest or two
        // meat buns (Scenario/CampaignRetailItems.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) (kind, buns) = Scenario.CampaignRetailItems.Decide(this, group.Source, _random, (kind, buns));
        var (x, z) = _rolePlaced[role] ? (_roleX[role], _roleZ[role]) : (group.X * 50, group.Z * 50);
        if (kind != 0)
            Spawn(kind, x, z, sequence, responses);
        for (var bun = 0; bun < buns; bun++)
            Spawn(BunKind, x + (bun == 0 ? -40 : 40), z, sequence, responses);
    }

    private void Spawn(byte kind, int x, int z, int sequence, List<byte[]> responses)
    {
        // testing.progression retail: only a free slot, a chest lasting (Scenario/CampaignRetailItems.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) { if (Scenario.CampaignRetailItems.Spawn(this, _itemKind, _itemAt, _itemX, _itemZ, ref _nextItem, kind, x, z, _now, sequence, responses)) ItemsDropped++; return; }
        var slot = (byte)_nextItem;
        _nextItem = (_nextItem + 1) % ItemSlots;
        _itemKind[slot] = kind;
        _itemAt[slot] = _now;
        _itemX[slot] = x;
        _itemZ[slot] = z;
        ItemsDropped++;
        responses.Add(CampaignBattleCodec.BuildItemSpawn(sequence, slot, kind,
            (ushort)Math.Clamp(x / 5, 0, 7999), (ushort)Math.Clamp(z / 5, 0, 7999)));
    }

    private void ExpireItems()
    {
        // testing.progression retail: a flask or a meat bun kept 120 s, a chest never freed (Scenario/CampaignRetailItems.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) { Scenario.CampaignRetailItems.Expire(this, _itemKind, _itemAt, _now); return; }
        for (var slot = 0; slot < ItemSlots; slot++)
        {
            if (_itemKind[slot] != 0 && _now - _itemAt[slot] > ItemLifetime)
                _itemKind[slot] = 0;
        }
    }

    public IReadOnlyList<byte[]> Poll(int sequence, TimeSpan? elapsed)
    {
        if (elapsed is null || Outcome is not null)
            return [];
        _now = elapsed.Value;
        var packets = new List<byte[]>();
        if (!_objectiveCleared && _now >= ObjectiveDisplay)
        {
            _objectiveCleared = true;
            packets.Add(CampaignBattleCodec.BuildClearObjective(sequence));
        }
        if (_now >= TimeSpan.FromSeconds(Plan.TimeLimitSeconds))
        {
            // The room's judgment is K.O.s.
            Outcome = KnockoutCount > 0 ? CampaignBattleOutcome.JudgedVictory : CampaignBattleOutcome.Draw;
            return packets;
        }
        if (_populated && _now - _lastStream >= StreamInterval)
        {
            _lastStream = _now;
            ExpireItems();
            if (ArenaNpcField.CampaignRespawnTimed)
                foreach (var group in _groups.Where(group => !group.Defeated && group.LeaderDown && group.CaptainDownAt is { } down &&
                    ArenaNpcField.CampaignLeaderlessDue(group.Source.Base < 0 ||
                        group.Source.Base < _bases.Length && _bases[group.Source.Base].Definition.Type == 2,
                        group.Source.Role, down, _now) &&
                    !ArenaNpcField.CampaignSurvivorsHold(_now, group.LastFight, group.Alive, group.Roles, _rolePlaced, _roleX, _roleZ, PlayerX, PlayerZ)))
                {
                    RetireGroup(group, sequence, packets);
                    group.Defeated = true;
                    group.ReturnAt = _now;
                }
            // Under troopRespawn timer / blocks a field formation comes back 40 s after its major, whatever stands.
            if (ArenaNpcField.CampaignMajorTimed)
                foreach (var group in _groups.Where(group => group.LeaderDown && group.CaptainDownAt is { } down &&
                    ArenaNpcField.CampaignMajorDue(group.Source.Base, group.Source.Role, down, _now)))
                {
                    if (!group.Defeated)
                        RetireGroup(group, sequence, packets);
                    // The members that fell less than a corpse's time ago may still lie on the client, which frees that record itself:
                    // event 33 releases it now, before the event 15 of the return.
                    for (var role = 0; role < _majorFell.Length; role++)
                        if (_majorFell[role].Group == group && _roleGroup[role] is null && ArenaNpcField.CampaignCorpseLies(_majorFell[role].At, _now))
                        {
                            packets.Add(CampaignBattleCodec.BuildRetire(sequence, (byte)role));
                            _roleFreeAt[role] = _roleFreeAt[role] > _now + RoleQuarantine ? _roleFreeAt[role] : _now + RoleQuarantine;
                            _majorFell[role] = default;
                        }
                    group.Defeated = true;
                    group.ReturnAt = _now;
                }
            ReturnTroops();
            // testing.troopReturn firstShown: the dot of a returned formation at once (CampaignBattleRuntime.TroopMap.cs).
            if (ArenaNpcField.CampaignShown) ShowReturned(sequence, packets);
            Retire(sequence, packets);
            var spawned = Activate(sequence, packets);
            foreach (var group in spawned)
                packets.Add(CampaignBattleCodec.BuildNpcGroup(sequence, group));
            if (spawned.Count > 0)
                packets.Add(CampaignBattleCodec.BuildSimulationActivation(sequence));
        }
        return packets;
    }

    /// <summary>Applies one reported hit; returns false (and nothing) when it does not count.</summary>
    public bool TryHit(byte attacker, byte target, int sequence, List<byte[]> responses, out bool knockedOut)
    {
        knockedOut = false;
        if (Outcome is not null || attacker >= _health.Length || target >= _health.Length || attacker == target)
            return false;
        var attackerTeam = TeamOf(attacker);
        var targetTeam = TeamOf(target);
        if (attackerTeam < 0 || targetTeam < 0 || attackerTeam == targetTeam ||
            _health[attacker] == 0 || _health[target] == 0 || _roleDead[attacker] || _roleDead[target])
            return false;
        var damage = attacker == 0 ? PlayerDamage : OfficerDamage;
        var minimum = target == 0 ? 1 : 0;
        var remaining = (ushort)Math.Max(minimum, _health[target] - damage);
        // testing.progression retail, testing.campaignDamage retail: the hit by the NPC stats formula, 400 / 120 where none applies.
        if ((Legacy.Server.Configuration.ProgressionRules.Retail || CampaignDamage.On) && !Scenario.CampaignRetailDamage.TryRemaining(this, attacker, _roleGroup[attacker]?.Source, _roleMember[attacker], target, _roleGroup[target]?.Source, _roleMember[target], _health[target], ref remaining)) return false;
        _health[target] = remaining;
        AppliedHits++;
        if (_roleGroup[attacker] is { } fighting)
            fighting.LastFight = _now;
        if (_roleGroup[target] is { } struck)
            struck.LastFight = _now;
        // testing.campaignDamage retail: the Life in the scale of the client's maximum (Scenario/CampaignRetailDamage.TestPeriod.cs).
        if (CampaignDamage.On) responses.Add(CampaignBattleCodec.BuildHealth(sequence, target, Scenario.CampaignRetailDamage.Shown(this, _roleGroup[target]?.Source, _roleMember[target], remaining))); else
        responses.Add(CampaignBattleCodec.BuildHealth(sequence, target, remaining));
        if (remaining != 0)
            return true;
        knockedOut = true;
        responses.Add(CampaignBattleCodec.BuildDefeat(sequence, target));
        if (attacker == 0)
        {
            KnockoutCount++;
            responses.Add(CampaignBattleCodec.BuildKnockoutCount(sequence, Plan.Player.ObjectId, KnockoutCount));
            var fallen = _roleGroup[target];
            if (fallen is not null && _roleMember[target] == fallen.Leader &&
                fallen.Source.Role is CampaignUnitRole.Officer or CampaignUnitRole.SupplyOfficer)
                OfficersDefeated++;
            Drop(target, fallen, sequence, responses);
            // testing.progression retail: Hua Tuo's Journal, a named enemy (or a Juggernaut) felled by the player
            // (Scenario/CampaignRetailEffects.cs).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) Scenario.CampaignRetailEffects.AfterKnockout(this, fallen?.Source, fallen is not null && _roleMember[target] == fallen.Leader, sequence, responses);
        }
        // testing.progression retail: a chest carrier felled by another hand drops its chest too (Scenario/CampaignRetailItems.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && attacker != 0 && Scenario.CampaignRetailItems.CarrierFell(this, _roleGroup[target]?.Source, _random)) Drop(target, _roleGroup[target], sequence, responses);
        if (_roleGroup[target] is { } group)
            Fall(group, _roleMember[target], target, attacker, attackerTeam, sequence, responses);
        return true;
    }

    private void Fall(Group group, int member, byte role, byte attacker, int attackerTeam, int sequence, List<byte[]> responses)
    {
        group.Alive[member] = false;
        _roleDead[role] = true;
        group.Roles[member] = 0;
        _roleGroup[role] = null;
        var leaderFell = member == group.Leader && !group.LeaderDown;
        if (member == group.Leader)
            group.LeaderDown = true;
        if (leaderFell) group.CaptainDownAt = _now;
        // testing.spirits campaign: the general of the enemy side fell (kept to the end of the battle).
        if (leaderFell && group.Source is { General: not 0, Team: 1 }) EnemyGeneralDown = group.Source.General;
        // Under troopRespawn timer / blocks a field formation's member keeps its role while its corpse may lie on the client: no group
        // takes it before then.
        if (ArenaNpcField.CampaignMajorFell(group.Source.Base, group.Source.Role))
            (_majorFell[role], _roleFreeAt[role]) = ((group, _now), _now + ArenaNpcField.MajorCorpseHold);
        // testing.troopReturn firstShown: the records its return releases (CampaignBattleRuntime.TroopMap.cs).
        else if (ArenaNpcField.CampaignShown) NoteFallen(group, role);
        if (group.Alive.All(alive => !alive))
        {
            group.Active = false;
            group.Defeated = true;
            if (ArenaNpcField.CampaignReturnAt(group.Source.Role, group.CaptainDownAt, _now) is { } respawnAt) group.ReturnAt = respawnAt; else
            group.ReturnAt = _now + TroopReturn;
        }
        if (group.Source.Base < 0 || group.Source.Base >= _bases.Length)
            return;
        var state = _bases[group.Source.Base];
        if (state.Fallen || attackerTeam == 2 || attackerTeam + 1 == state.Owner)
            return;
        var keyRole = group.Source.Role is CampaignUnitRole.Captain or CampaignUnitRole.Officer or
            CampaignUnitRole.SupplyOfficer or CampaignUnitRole.Juggernaut;
        var type = state.Definition.Type;
        bool falls;
        if (type == 2)
        {
            if (group.Source.Role == CampaignUnitRole.Soldier)
                state.TroopKnockouts++;
            falls = state.TroopKnockouts >= TroopQuota;
        }
        else if (type is 1 or 4 or 5 or 6)
        {
            falls = keyRole && leaderFell && _groups.Where(other => other.Source.Base == state.Definition.Index &&
                other.Source.Role == group.Source.Role).All(other => other.LeaderDown);
        }
        else
        {
            // Type 0 (fake camps) never fall.
            falls = false;
        }
        if (!falls)
            return;
        var capturer = attacker == 0 ? Plan.Player.ObjectId : _roleGroup[attacker]?.Source.ObjectId ?? Plan.Player.ObjectId;
        if (attacker == 0)
            BasesCaptured++;
        state.Fallen = true;
        var newOwner = (byte)(attackerTeam + 1);
        responses.Add(CampaignBattleCodec.BuildBaseState(sequence, state.Definition.Index, newOwner, capturer));
        if (!state.Definition.IsSupply)
            state.Owner = newOwner;
        // The old garrison leaves with the base.
        foreach (var other in _groups.Where(other => other.Source.Base == state.Definition.Index && !other.Defeated))
        {
            if (other.Active)
                RetireGroup(other, sequence, responses);
            other.Defeated = true;
            other.ReturnAt = TimeSpan.MaxValue;
        }
        if (_bases.All(item => item.Owner != 2 || item.Definition.Type is 0 or 5))
            Outcome = CampaignBattleOutcome.Victory;
    }

    private void ReturnTroops()
    {
        foreach (var group in _groups)
        {
            if (!group.Defeated || group.Source.Role != CampaignUnitRole.Soldier || group.Source.Base >= _bases.Length ||
                _now < group.ReturnAt)
                continue;
            // Field troop formations return as well.
            if (group.Source.Base >= 0 && (_bases[group.Source.Base].Fallen || _bases[group.Source.Base].Definition.Type != 2))
                continue;
            if (ArenaNpcField.CampaignHolds(group.Source.Base, group.Source.X, group.Source.Z, PlayerX, PlayerZ, _rolePlaced[0])) continue;
            if (ArenaNpcField.CampaignRespawnTimed) { group.NeedsRearm = true; group.CaptainDownAt = null; }
            if (ArenaNpcField.CampaignShown) group.NeedsRearm = true;
            Array.Fill(group.Alive, true);
            group.Defeated = false;
            group.LeaderDown = false;
            group.X = group.Source.X;
            group.Z = group.Source.Z;
        }
    }

    private void Retire(int sequence, List<byte[]> packets)
    {
        foreach (var group in _groups.Where(group => group.Active))
        {
            if (Distance(group) <= (group.IsSoldier ? SoldierRetirementRadius : RetirementRadius) ||
                _now - group.LastFight < EngagementHold)
                continue;
            RetireGroup(group, sequence, packets);
        }
    }

    private void RetireGroup(Group group, int sequence, List<byte[]> packets)
    {
        for (var member = 0; member < group.Roles.Length; member++)
        {
            var role = group.Roles[member];
            if (role == 0)
                continue;
            packets.Add(CampaignBattleCodec.BuildRetire(sequence, role));
            _roleGroup[role] = null;
            _health[role] = 0;
            _roleFreeAt[role] = _now + RoleQuarantine;
            group.Roles[member] = 0;
        }
        // testing.spirits campaign: the last members of a fallen general leave the field and he does not come back.
        if (group.LeaderDown && group.Source.General != 0) packets.Add(SpiritCampaign.Down(sequence, group.Source.ObjectId));
        group.Active = false;
        group.X = group.Source.X;
        group.Z = group.Source.Z;
    }

    private List<CampaignNpcGroup> Activate(int sequence, List<byte[]> packets)
    {
        var spawned = new List<CampaignNpcGroup>();
        var candidates = _groups
            .Where(group => !group.Active && !group.Defeated && !(group.LeaderDown && group.Source.General != 0) && !Waits(group) &&
                Distance(group) <= (group.IsSoldier ? SoldierActivationRadius : ActivationRadius))
            .OrderBy(group => group.Priority)
            .ThenBy(Distance)
            .ToList();
        foreach (var group in candidates)
        {
            var members = Enumerable.Range(0, group.Source.GroupSize).Where(member => group.Alive[member]).ToList();
            if (members.Count == 0)
                continue;
            var roles = TakeRoles(members.Count);
            if (roles is null)
            {
                // No free roles: a squad that is not fighting makes room for an officer, captain or commander; the roles return after the
                // quarantine, the group comes at a later tick.
                if (group.IsSoldier)
                    break;
                var freed = 0;
                foreach (var squad in _groups
                    .Where(other => other.Active && other.IsSoldier && _now - other.LastFight >= EngagementHold)
                    .OrderByDescending(Distance))
                {
                    if (freed >= members.Count)
                        break;
                    freed += squad.Roles.Count(role => role != 0);
                    RetireGroup(squad, sequence, packets);
                }
                continue;
            }
            for (var index = 0; index < members.Count; index++)
            {
                var role = roles[index];
                var member = members[index];
                var isLeader = index == members.Count - 1;
                group.Roles[member] = role;
                _roleGroup[role] = group;
                _roleMember[role] = member;
                _roleDead[role] = false;
                _rolePlaced[role] = false;
                _health[role] = isLeader ? group.Source.LeaderHealth : group.Source.SubordinateHealth;
                // testing.campaignDamage retail: a member that outlived its leader holds a member's Life
                // (Scenario/CampaignRetailDamage.TestPeriod.cs).
                if (CampaignDamage.On) _health[role] = Scenario.CampaignRetailDamage.FieldLife(this, group.Source, member, _health[role]);
                if (ArenaNpcField.CampaignShown) _majorFell[role] = default;
            }
            group.Active = true;
            group.X = group.Source.X;
            group.Z = group.Source.Z;
            if (group.NeedsRearm) { group.NeedsRearm = false; packets.Add(ArenaNpcField.CampaignRearm(sequence, group.Source.ObjectId, group.Source.Base)); }
            spawned.Add(CampaignBattleCodec.GroupOf(group.Source, roles[^1], roles[..^1]));
        }
        return spawned;
    }

    private byte[]? TakeRoles(int count)
    {
        var roles = new List<byte>(count);
        for (var role = (int)CampaignNpcPlanner.FirstNpcRole; role <= CampaignNpcPlanner.LastRole && roles.Count < count; role++)
        {
            if (_roleGroup[role] is null && _roleFreeAt[role] <= _now)
                roles.Add((byte)role);
        }
        return roles.Count == count ? [.. roles] : null;
    }

    private int Distance(Group group)
    {
        var dx = group.X - PlayerX;
        var dz = group.Z - PlayerZ;
        return (int)Math.Sqrt(dx * dx + dz * dz);
    }
}
