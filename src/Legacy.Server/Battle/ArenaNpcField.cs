using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The NPC troops of a PvP battle, shared by every player's client.</summary>
public sealed partial class ArenaNpcField
{
    /// <summary>A player's hit on a troop, and the distances in authored units.</summary>
    public const ushort PlayerDamage = CampaignBattleRuntime.PlayerDamage;
    public const int ActivationRadius = CampaignBattleRuntime.ActivationRadius;
    public const int RetirementRadius = CampaignBattleRuntime.RetirementRadius;
    public const int SoldierActivationRadius = CampaignBattleRuntime.SoldierActivationRadius;
    public const int SoldierRetirementRadius = CampaignBattleRuntime.SoldierRetirementRadius;
    public static readonly TimeSpan StreamInterval = CampaignBattleRuntime.StreamInterval;
    public static readonly TimeSpan EngagementHold = CampaignBattleRuntime.EngagementHold;
    public static readonly TimeSpan RoleQuarantine = CampaignBattleRuntime.RoleQuarantine;

    private static RoleQuarantineTestingRule _roleQuarantineRule = RoleQuarantineTestingRule.TwoSeconds;

    /// <summary>
    /// How long a role the world gave up waits before another group takes it (testing.roleQuarantine, set once at start).
    /// </summary>
    public static RoleQuarantineTestingRule RoleQuarantineRule => _roleQuarantineRule;

    /// <summary>
    /// The rule of every field and every seat's view created afterwards (<see cref="SeatView.UseQuarantine"/>); a value outside the enum is
    /// refused and the rule stays.
    /// </summary>
    public static void UseRoleQuarantineRule(RoleQuarantineTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException(
                $"testing.roleQuarantine must be twoSeconds, fiveSeconds or fifteenSeconds; the configuration gives {rule:D}.");
        _roleQuarantineRule = rule;
        SeatView.UseQuarantine(RoleQuarantineOf(rule));
    }

    /// <summary>The quarantine of a value of testing.roleQuarantine (<see cref="RoleQuarantine"/>, 2 s, under twoSeconds).</summary>
    public static TimeSpan RoleQuarantineOf(RoleQuarantineTestingRule rule) => rule switch
    {
        RoleQuarantineTestingRule.FiveSeconds => TimeSpan.FromSeconds(5),
        RoleQuarantineTestingRule.FifteenSeconds => TimeSpan.FromSeconds(15),
        _ => RoleQuarantine,
    };

    /// <summary>The quarantine of this field (testing.roleQuarantine when it was created).</summary>
    private readonly TimeSpan _roleQuarantine = RoleQuarantineOf(_roleQuarantineRule);

    /// <summary>The start line of testing.roleQuarantine.</summary>
    public static string RoleQuarantineStartLine(RoleQuarantineTestingRule rule) =>
        $"Role quarantine: {rule} (an NPC role the world gave up waits {RoleQuarantineOf(rule).TotalSeconds:0} s before another " +
        "group takes it, in the shared world and in every seat's view).";

    /// <summary>
    /// A troop formation comes back some time after its captain fell; field officers, supply officers and the garrison of a fallen base
    /// never.
    /// </summary>
    public static readonly TimeSpan TroopReturn = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan FieldTroopReturn = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan BaseTroopReturn = TimeSpan.FromSeconds(10);

    /// <summary>Optional log sink for the troop returns.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>A formation's return fell due: object, its captain's fall, the due time, survivors, whether it was materialized.</summary>
    public Action<ushort, DateTimeOffset, DateTimeOffset, int, bool>? Returned { get; set; }

    private readonly List<ushort> _rearms = [];

    /// <summary>The layout objects of the returned formations that were materialized since the last call.</summary>
    public IReadOnlyList<ushort> TakeRearms()
    {
        var taken = _rearms.ToArray();
        _rearms.Clear();
        return taken;
    }

    /// <summary>The Troops base (type 2) whose squad this object is, or -1 (field groups and other bases).</summary>
    public int TroopsBaseOf(ushort objectId)
    {
        var group = _groups.FirstOrDefault(item => item.Source.ObjectId == objectId);
        return group is not null && group.Source.Base >= 0 && group.Source.Base < _bases.Length &&
            _bases[group.Source.Base].Definition.Type == 2 ? group.Source.Base : -1;
    }

    private sealed class Group(CampaignNpcSource source)
    {
        public CampaignNpcSource Source { get; } = source;
        public bool[] Alive { get; } = Enumerable.Repeat(true, source.GroupSize).ToArray();
        public ushort[] Roles { get; } = new ushort[source.GroupSize];
        public bool Active { get; set; }
        public bool Defeated { get; set; }
        public bool LeaderDown { get; set; }
        public DateTimeOffset LastFight { get; set; } = DateTimeOffset.MinValue;
        public DateTimeOffset ReturnAt { get; set; }
        public DateTimeOffset? CaptainDownAt { get; set; }
        public bool NeedsRearm { get; set; }

        /// <summary>Under wide: the seats whose view holds the group (bit p: seat p).</summary>
        public int Holders { get; set; }

        /// <summary>Under wide: the Life each member kept when the group went quiet (0: none kept).</summary>
        public ushort[]? Kept { get; set; }
        public int Leader => Source.GroupSize - 1;
        public bool PracticeOfficer => Source is { Prototype: 104, Team: 2, GroupSize: 1, Base: < 0 };
        public bool IsSoldier => Source.Role == CampaignUnitRole.Soldier;
        public int Priority => Source.Role switch
        {
            CampaignUnitRole.Soldier => 2,
            CampaignUnitRole.Commander => 1,
            _ => 0,
        };
    }

    private sealed class BaseState(CampaignMeleeBase definition)
    {
        public CampaignMeleeBase Definition { get; } = definition;
        public byte Owner { get; set; } = definition.Owner;
        public bool Fallen { get; set; }
        public int TroopKnockouts { get; set; }
        public int SupplyOfficersDown { get; set; }
        public int KeyHealth { get; set; }
        public int KeyDamage { get; set; }
        public byte Meter { get; set; }

        /// <summary>The groups that hold the base now (the authored garrison, or the one built at its last capture).</summary>
        public List<Group> Garrison { get; } = [];
    }

    /// <summary>A base meter that moved: the base and its new value 0..8 (event 17).</summary>
    public readonly record struct MeterChange(byte Base, byte Value);

    /// <summary>The eight arrows of a base's objective line.</summary>
    public const int MeterArrows = 8;

    /// <summary>
    /// A member that fell: its group's source, whether it was the leader, and whether it was the second supply officer of its base.
    /// </summary>
    public sealed record NpcFall(CampaignNpcSource Source, bool Leader, bool SecondSupplyOfficer);

    /// <summary>A base that fell: its index, the new wire owner (event 6 state) and the garrison roles retired with it.</summary>
    public sealed record BaseCapture(byte Index, byte Owner, IReadOnlyList<ushort> Retired)
    {
        /// <summary>The objects of the new owner's garrison.</summary>
        public IReadOnlyList<ushort> Garrison { get; init; } = [];
    }

    /// <summary>
    /// Builds the garrison of a captured base for its new owner (<see cref="CampaignGarrisons.Rebuild"/>); null leaves the base without
    /// one.
    /// </summary>
    public Func<CampaignMeleeBase, byte, IReadOnlyList<CampaignNpcSource>>? GarrisonBuilder { get; set; }

    private readonly List<Group> _groups;
    private readonly BaseState[] _bases;
    private readonly Group?[] _roleGroup = new Group?[NpcIds.Capacity];
    private readonly int[] _roleMember = new int[NpcIds.Capacity];

    /// <summary>The role event 29 made its group's leader (the last member alive when the group was materialized).</summary>
    private readonly bool[] _clientLeader = new bool[NpcIds.Capacity];

    private readonly ushort[] _health = new ushort[NpcIds.Capacity];
    private readonly DateTimeOffset[] _roleFreeAt = new DateTimeOffset[NpcIds.Capacity];
    private DateTimeOffset _lastStream = DateTimeOffset.MinValue;

    public ArenaNpcField(IReadOnlyList<CampaignNpcSource> sources, IReadOnlyList<CampaignMeleeBase>? bases = null)
        : this(NpcIds.BeginWorld(NpcIds.PhaseOf(NpcIds.Views)), sources, bases)
    {
    }

    public ArenaNpcField(IReadOnlyList<CampaignNpcSource> sources, IReadOnlyList<CampaignMeleeBase>? bases, NpcViewsPhase phase)
        : this(NpcIds.BeginWorld(phase), sources, bases)
    {
    }

    private ArenaNpcField(NpcIds.WorldBuild build, IReadOnlyList<CampaignNpcSource> sources, IReadOnlyList<CampaignMeleeBase>? bases)
    {
        _phase = build.End();
        _pool = NpcIds.PoolOf(_phase);
        ArgumentNullException.ThrowIfNull(sources);
        _groups = sources.Select(source => new Group(source)).ToList();
        _bases = (bases ?? []).Select(item => new BaseState(item)).ToArray();
        foreach (var state in _bases)
        {
            state.Garrison.AddRange(_groups.Where(group => group.Source.Base == state.Definition.Index));
            state.KeyHealth = state.Garrison.Where(group => IsKey(group.Source.Role)).Sum(group => (int)group.Source.LeaderHealth);
        }
    }

    /// <summary>The meter of a base now (0..8).</summary>
    public byte MeterOf(int baseIndex) => _bases[baseIndex].Meter;

    private static bool IsKey(CampaignUnitRole role) => role is CampaignUnitRole.Captain or CampaignUnitRole.Officer or
        CampaignUnitRole.SupplyOfficer or CampaignUnitRole.Juggernaut;

    /// <summary>Wire owner of a base now (1 team 0, 2 team 1, 3 neutral).</summary>
    public byte OwnerOf(int baseIndex) => _bases[baseIndex].Owner;

    public bool HasFallen(int baseIndex) => _bases[baseIndex].Fallen;

    /// <summary>The roles an object's members hold now, in member order (the leader last; 0 = none).</summary>
    public IReadOnlyList<ushort> RolesOf(ushort objectId) =>
        _groups.FirstOrDefault(group => group.Source.ObjectId == objectId)?.Roles.ToArray() ?? [];

    /// <summary>The layout object of the group whose member holds this role, or null.</summary>
    public ushort? ObjectOf(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group ? group.Source.ObjectId : null;

    /// <summary>The ids this world holds (<see cref="NpcIds.Capacity"/> when it was built).</summary>
    public int Capacity => _health.Length;

    public int Groups => _groups.Count;
    public int ActiveGroups => _groups.Count(group => group.Active);
    public int ActiveRoles => _roleGroup.Count(group => group is not null);

    public static bool IsNpcRole(ushort role) => NpcIds.IsNpcId(role);

    /// <summary>The roles the group of a live NPC role holds now (member order, 0 = none), or nothing.</summary>
    public IReadOnlyList<ushort> RolesOfGroupOf(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group ? group.Roles : [];

    /// <summary>The source of the group a live NPC role belongs to, or null.</summary>
    public CampaignNpcSource? SourceOfRole(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group ? group.Source : null;

    /// <summary>The team of a live NPC role (0, 1, or 2 neutral), or -1.</summary>
    public int TeamOf(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group ? group.Source.Team : -1;

    public ushort HealthOf(ushort role) => role < _health.Length ? _health[role] : (ushort)0;

    /// <summary>The Life a live NPC role started with (its group's leader or subordinate health), or 0.</summary>
    public ushort MaximumOf(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group
        ? _roleMember[role] == group.Leader ? group.Source.LeaderHealth : group.Source.SubordinateHealth
        : (ushort)0;

    /// <summary>A live NPC role the clients hold as its group's leader.</summary>
    public bool IsClientLeader(ushort role) => IsWorldId(role) && _roleGroup[role] is not null && _clientLeader[role];

    /// <summary>The objects of the groups <see cref="Present"/> shows whose leader fell.</summary>
    public IReadOnlyList<ushort> LeaderDownObjects()
    {
        var objects = new List<ushort>();
        foreach (var group in _groups)
            if (group.Active && group.LeaderDown && Enumerable.Range(0, group.Source.GroupSize).Any(member => group.Alive[member] && group.Roles[member] != 0))
                objects.Add(group.Source.ObjectId);
        return objects;
    }

    /// <summary>A live role that leads a key group of a base garrison (its lost Life drives the base meter, event 17).</summary>
    public bool IsBaseKeyLeader(ushort role) => IsWorldId(role) && _roleGroup[role] is { } group &&
        _roleMember[role] == group.Leader && group.Source.Base >= 0 && IsKey(group.Source.Role);

    /// <summary>
    /// Raises a live NPC role's Life by up to <paramref name="amount"/>, never above its start; false when nothing changed.
    /// </summary>
    public bool TryHeal(ushort role, int amount, out ushort health)
    {
        health = HealthOf(role);
        var maximum = MaximumOf(role);
        if (amount <= 0 || health == 0 || health >= maximum)
            return false;
        _health[role] = health = (ushort)Math.Min(maximum, health + amount);
        return true;
    }

    /// <summary>The groups materialized now, as event 29 shows them (for a client that arrives later).</summary>
    public IReadOnlyList<ArenaNpcGroup> Present()
    {
        var present = new List<ArenaNpcGroup>();
        foreach (var group in _groups.Where(group => group.Active))
        {
            var roles = Enumerable.Range(0, group.Source.GroupSize).Where(member => group.Alive[member] && group.Roles[member] != 0)
                .Select(member => group.Roles[member]).ToArray();
            if (roles.Length > 0)
                present.Add(ArenaNpcGroup.Of(group.Source, roles[^1], roles[..^1]));
        }
        return present;
    }

    /// <summary>One streaming step.</summary>
    public (IReadOnlyList<ushort> Retired, IReadOnlyList<ArenaNpcGroup> Spawned) Stream(DateTimeOffset now,
        IReadOnlyList<(int X, int Z)> players, bool force = false)
    {
        var retired = new List<ushort>();
        var spawned = new List<ArenaNpcGroup>();
        if (players.Count == 0 && GarrisonSummary) EndGarrisonStays(now, "left");
        if (ViewsOn) { _woken.Clear(); SweepViews(now); }
        if (ViewsOn && players.Count > 0 && !force && now - _lastStream < StreamInterval) { StreamViews(now, players); return (retired, Woken(spawned)); }
        if (players.Count == 0 || !force && now - _lastStream < StreamInterval)
            return (retired, spawned);
        _lastStream = now;
        // The practice officer and soldier formations come back (field formations and the squads of a troops base that still stands), the
        // whole formation some time after its captain fell.
        foreach (var group in _groups.Where(group => group.LeaderDown && group.CaptainDownAt is not null && now >= group.ReturnAt &&
                     Returns(group)))
        {
            // Under troopRespawn timer / blocks no hold of its survivors keeps a field formation past the 40 s after its major.
            if (!MajorTimed(group))
            if (group.Active && now - group.LastFight < EngagementHold)
                continue;
            if (!MajorTimed(group))
            if (!group.PracticeOfficer && HoldsReturn(group, now))
                continue;
            if (!group.PracticeOfficer && HoldsPresence(group, players, now)) continue;
            if (ReservePool && !TakeBaseReserve(group, now)) continue;
            var survivors = group.Alive.Count(alive => alive);
            var wasActive = group.Active;
            if (group.Active)
                RetireFor(group, now, retired, "return (its captain fell)", players);
            if (MapShared) NoteMapReturn(group, retired);
            RetireStale(group, retired);
            Returned?.Invoke(group.Source.ObjectId, group.CaptainDownAt!.Value, group.ReturnAt, survivors, wasActive);
            Log?.Invoke($"troop return: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}" +
                $"{(group.Source.Base >= 0 ? $" base {group.Source.Base}" : "")}, {(now - group.CaptainDownAt!.Value).TotalSeconds:0.0} s " +
                $"after its captain fell, {survivors} survivor(s) retired first");
            Array.Fill(group.Alive, true);
            group.Defeated = false;
            group.LeaderDown = false;
            group.CaptainDownAt = null;
            if (ReservePool) TrimToBaseReserve(group);
            group.NeedsRearm = true;
            group.Kept = null;
        }
        if (ViewsOn) { StreamViews(now, players); return (retired, Woken(spawned)); }
        if (_streaming is Configuration.NpcStreamingTestingRule.Nearest or Configuration.NpcStreamingTestingRule.Garrison)
        {
            StreamNearest(now, players, retired, spawned);
            return (retired, spawned);
        }
        foreach (var group in _groups.Where(group => group.Active))
        {
            if (Distance(group, players) <= (group.IsSoldier ? SoldierRetirementRadius : RetirementRadius) ||
                now - group.LastFight < EngagementHold || KeepsSeenGroup(group))
                continue;
            RetireFor(group, now, retired, "distance", players);
        }
        // The 120 NPC roles (8..127) are shared by every client.
        var queues = players.Select(player => new Queue<Group>(_groups
            // A group whose leader fell comes back only whole, with its return (event 15 re-arms it).
            .Where(group => !group.Active && !group.Defeated && !group.LeaderDown &&
                DistanceTo(group, player) <= (group.IsSoldier ? SoldierActivationRadius : ActivationRadius))
            .OrderBy(group => DistanceTo(group, player) / RingWidth).ThenBy(group => group.Priority)
            .ThenBy(group => DistanceTo(group, player)))).ToList();
        Rebalance(now, players, queues, retired);
        var used = Used(players);
        var turns = Enumerable.Range(0, players.Count).OrderBy(index => used[index]).Select(index => queues[index]).ToList();
        var taken = new HashSet<Group>();
        var exhausted = false;
        for (var progress = true; progress && !exhausted;)
        {
            progress = false;
            foreach (var queue in turns)
            {
                while (queue.Count > 0 && taken.Contains(queue.Peek()))
                    queue.Dequeue();
                if (queue.Count == 0)
                    continue;
                var group = queue.Dequeue();
                taken.Add(group);
                if (!TryActivate(group, now, spawned))
                {
                    exhausted = true;
                    break;
                }
                progress = true;
            }
        }
        return (retired, spawned);
    }

    /// <summary>Width of the distance rings of the fair order, in authored units.</summary>
    public const int RingWidth = 40;

    private bool TryActivate(Group group, DateTimeOffset now, List<ArenaNpcGroup> spawned)
    {
        var members = Enumerable.Range(0, group.Source.GroupSize).Where(member => group.Alive[member]).ToList();
        if (members.Count == 0)
            return true;
        var roles = TakeRoles(members.Count, now);
        if (roles is null)
            return false;
        for (var index = 0; index < members.Count; index++)
        {
            var role = roles[index];
            var member = members[index];
            group.Roles[member] = role;
            _roleGroup[role] = group;
            ClearFallen(role);
            _roleMember[role] = member;
            _health[role] = index == members.Count - 1 ? group.Source.LeaderHealth : group.Source.SubordinateHealth;
            _clientLeader[role] = index == members.Count - 1;
        }
        group.Active = true;
        if (group.NeedsRearm)
        {
            group.NeedsRearm = false;
            if (!MapReturnSent(group))
            _rearms.Add(group.Source.ObjectId);
        }
        spawned.Add(ArenaNpcGroup.Of(group.Source, roles[^1], roles[..^1]));
        return true;
    }

    /// <summary>
    /// When the roles are used up and a player holds less than half of its share (120 / players) while groups wait near it, the player with
    /// the most roles gives back its farthest quiet groups (not fighting within <see cref="EngagementHold"/>), never going below its own
    /// share.
    /// </summary>
    private void Rebalance(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players, List<Queue<Group>> queues, List<ushort> retired)
    {
        if (players.Count < 2 || FreeRoles(now) >= RebalanceThreshold)
            return;
        var share = _pool.Length / players.Count;
        var used = Used(players);
        for (var needy = 0; needy < players.Count; needy++)
        {
            if (used[needy] >= share / 2 || queues[needy].Count == 0)
                continue;
            var need = queues[needy].Peek().Alive.Count(alive => alive);
            var donor = Enumerable.Range(0, players.Count).Where(index => index != needy).OrderByDescending(index => used[index]).First();
            var victims = _groups.Where(group => group.Active && now - group.LastFight >= EngagementHold &&
                    OwnerOf(group, players) == donor)
                .OrderByDescending(group => DistanceTo(group, players[donor])).ToList();
            var freed = 0;
            foreach (var victim in victims)
            {
                var count = victim.Roles.Count(role => role != 0);
                if (freed >= need || used[donor] - count < share)
                    break;
                if (KeepsSeenGroup(victim))
                    continue;
                RetireFor(victim, now, retired, "rebalance", players);
                freed += count;
                used[donor] -= count;
            }
        }
    }

    /// <summary>The live roles of the groups nearest to each player (for the log).</summary>
    public IReadOnlyList<int> RolesPerPlayer(IReadOnlyList<(int X, int Z)> players) => players.Count == 0 ? [] : Used(players);

    /// <summary>The live roles of the groups nearest to each player.</summary>
    private int[] Used(IReadOnlyList<(int X, int Z)> players)
    {
        var used = new int[players.Count];
        foreach (var group in _groups.Where(group => group.Active))
            used[OwnerOf(group, players)] += group.Roles.Count(role => role != 0);
        return used;
    }

    /// <summary>Below this many free roles the players' shares are balanced.</summary>
    public const int RebalanceThreshold = 10;

    private int FreeRoles(DateTimeOffset now)
    {
        var free = 0;
        foreach (var role in _pool)
            if (_roleGroup[role] is null && _roleFreeAt[role] <= now)
                free++;
        return free;
    }

    private static int OwnerOf(Group group, IReadOnlyList<(int X, int Z)> players)
    {
        var owner = 0;
        for (var index = 1; index < players.Count; index++)
            if (DistanceTo(group, players[index]) < DistanceTo(group, players[owner]))
                owner = index;
        return owner;
    }

    private static int DistanceTo(Group group, (int X, int Z) player) =>
        (int)Math.Sqrt((double)(group.Source.X - player.X) * (group.Source.X - player.X) +
            (double)(group.Source.Z - player.Z) * (group.Source.Z - player.Z));

    /// <summary>A hit on an NPC role; false when the role holds no live member.</summary>
    public bool TryDamage(ushort role, ushort damage, DateTimeOffset now, out ushort remaining, out bool fell) =>
        TryDamage(role, damage, now, -1, out remaining, out fell, out _, out _, out _);

    /// <summary>A hit on an NPC role by a member of <paramref name="attackerTeam"/> (0 / 1; 2 or -1 never capture).</summary>
    public bool TryDamage(ushort role, ushort damage, DateTimeOffset now, int attackerTeam, out ushort remaining, out bool fell,
        out BaseCapture? capture, out NpcFall? fallen, out MeterChange? meter)
    {
        remaining = 0;
        fell = false;
        capture = null;
        fallen = null;
        meter = null;
        if (!IsWorldId(role) || _roleGroup[role] is not { } group || _health[role] == 0)
            return false;
        _health[role] = (ushort)Math.Max(0, _health[role] - damage);
        remaining = _health[role];
        group.LastFight = now;
        if (remaining != 0)
            return true;
        fell = true;
        var member = _roleMember[role];
        group.Alive[member] = false;
        group.Roles[member] = 0;
        NoteFallen(role, group);
        _roleGroup[role] = null;
        _roleFreeAt[role] = now + _roleQuarantine;
        var leaderFell = member == group.Leader && !group.LeaderDown;
        if (member == group.Leader)
            group.LeaderDown = true;
        if (leaderFell && IsKey(group.Source.Role))
            meter = KeyUnitFell(group, attackerTeam);
        if (leaderFell && Returns(group))
        {
            group.CaptainDownAt = now;
            group.ReturnAt = now + (group.Source.Base >= 0 ? BaseTroopReturn : FieldTroopReturn);
            if (RespawnTimed) group.ReturnAt = FieldReturnAt(group, now);
            if (ReservePool) group.ReturnAt = BaseReserveReturnAt(group, now);
            if (group.PracticeOfficer) group.ReturnAt = now + TimeSpan.FromSeconds(5);
            Log?.Invoke($"troop captain down: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}" +
                $"{(group.Source.Base >= 0 ? $" base {group.Source.Base}" : "")}; the formation returns at {group.ReturnAt:HH:mm:ss}");
        }
        var secondSupply = leaderFell && group.Source.Role == CampaignUnitRole.SupplyOfficer &&
            group.Source.Base >= 0 && group.Source.Base < _bases.Length && ++_bases[group.Source.Base].SupplyOfficersDown == 2;
        fallen = new NpcFall(group.Source, member == group.Leader, secondSupply);
        if (group.Alive.All(alive => !alive))
        {
            group.Active = false;
            if (MapShared) NoteMapDefeat(group, role);
            group.Defeated = true;
            if (group.CaptainDownAt is null)
                group.ReturnAt = DateTimeOffset.MaxValue;
        }
        if (group.Source.Role == CampaignUnitRole.Soldier)
            meter = Advance(group, attackerTeam, troops: 1, leader: member == group.Leader) ?? meter;
        capture = Capture(group, leaderFell, attackerTeam, now);
        if (capture is not null)
        {
            // No event 17 goes with a capture: event 6's rebuild sets the meter to 0 on the client, and a supply base, which is not
            // rebuilt, keeps its last value.
            _bases[capture.Index].Meter = 0;
            meter = null;
        }
        return true;
    }

    private MeterChange? Advance(Group group, int attackerTeam, int troops, bool leader = false)
    {
        if (group.Source.Base < 0 || group.Source.Base >= _bases.Length || attackerTeam is < 0 or > 1)
            return null;
        var state = _bases[group.Source.Base];
        if (state.Definition.Type != 2 || attackerTeam + 1 == state.Owner || !state.Garrison.Contains(group))
            return null;
        var meter = TroopMeterAfter(group.Source.Base, state.TroopKnockouts + troops, leader);
        if (meter == state.Meter)
            return null;
        state.Meter = meter;
        return new MeterChange(state.Definition.Index, meter);
    }

    /// <summary>
    /// A key unit of a base fell (a captain, the officer, a supply officer, a juggernaut; <see cref="BaseCaptureMeter"/>): the meter is 8 /
    /// N per fallen key unit of its garrison.
    /// </summary>
    private MeterChange? KeyUnitFell(Group group, int attackerTeam)
    {
        if (group.Source.Base < 0 || group.Source.Base >= _bases.Length || attackerTeam is < 0 or > 1)
            return null;
        var state = _bases[group.Source.Base];
        if (state.Definition.Type == 2 || state.Fallen && state.Definition.IsSupply || attackerTeam + 1 == state.Owner ||
            !state.Garrison.Contains(group))
            return null;
        var down = 0;
        foreach (var other in state.Garrison)
            if (IsKey(other.Source.Role) && other.LeaderDown)
                down++;
        var meter = BaseCaptureMeter.AfterKeyUnits(state.Definition.Type, down);
        if (meter == state.Meter)
            return null;
        state.Meter = meter;
        return new MeterChange(state.Definition.Index, meter);
    }

    /// <summary>A troops base falls after 100 of its soldiers (table 18, 654), as <see cref="CampaignBattleRuntime.TroopQuota"/>.</summary>
    public const int TroopQuota = CampaignBattleRuntime.TroopQuota;

    private BaseCapture? Capture(Group group, bool leaderFell, int attackerTeam, DateTimeOffset now)
    {
        if (group.Source.Base < 0 || group.Source.Base >= _bases.Length || attackerTeam is < 0 or > 1)
            return null;
        var state = _bases[group.Source.Base];
        // A supply base falls once (it is destroyed); any other base can be taken again, by its current garrison.
        if (state.Fallen && state.Definition.IsSupply || attackerTeam + 1 == state.Owner || !state.Garrison.Contains(group))
            return null;
        var keyRole = group.Source.Role is CampaignUnitRole.Captain or CampaignUnitRole.Officer or
            CampaignUnitRole.SupplyOfficer or CampaignUnitRole.Juggernaut;
        bool falls;
        switch (state.Definition.Type)
        {
            case 2:
                if (group.Source.Role == CampaignUnitRole.Soldier)
                    state.TroopKnockouts++;
                falls = state.TroopKnockouts >= TroopQuota;
                break;
            case 1 or 4 or 5 or 6:
                falls = keyRole && leaderFell && state.Garrison.Where(other => other.Source.Role == group.Source.Role)
                    .All(other => other.LeaderDown);
                break;
            default:
                falls = false;
                break;
        }
        return falls ? Fall(state, attackerTeam, now) : null;
    }

    /// <summary>
    /// A Tower base (type 3) lost a tower to <paramref name="attackerTeam"/>: the meter is 8 / N per fallen tower, and the base falls with
    /// its last tower.
    /// </summary>
    public MeterChange? TowerFell(int baseIndex, int towersDown, int towers, int attackerTeam, DateTimeOffset now,
        out BaseCapture? capture)
    {
        capture = null;
        if (baseIndex < 0 || baseIndex >= _bases.Length || attackerTeam is < 0 or > 1)
            return null;
        var state = _bases[baseIndex];
        if (state.Definition.Type != TowerBaseType || attackerTeam + 1 == state.Owner || towers <= 0)
            return null;
        if (towersDown >= towers)
        {
            capture = Fall(state, attackerTeam, now);
            state.Meter = 0;
            return null;
        }
        var meter = BaseCaptureMeter.AfterKeyUnits(state.Definition.Type, towersDown);
        if (meter == state.Meter)
            return null;
        state.Meter = meter;
        return new MeterChange(state.Definition.Index, meter);
    }

    /// <summary>The base type whose key units are its towers.</summary>
    public const int TowerBaseType = 3;

    public IReadOnlyList<ushort> DefeatTowerGuards(int baseIndex, int x, int z, DateTimeOffset now, out ushort objectId)
    {
        objectId = 0;
        if (baseIndex < 0 || baseIndex >= _bases.Length)
            return [];
        Group? nearest = null;
        var best = long.MaxValue;
        foreach (var group in _bases[baseIndex].Garrison)
        {
            if (group.Source.Role != CampaignUnitRole.TowerGuard || group.Defeated)
                continue;
            var distance = (long)(group.Source.X - x) * (group.Source.X - x) + (long)(group.Source.Z - z) * (group.Source.Z - z);
            if (distance < best)
                (nearest, best) = (group, distance);
        }
        if (nearest is null)
            return [];
        objectId = nearest.Source.ObjectId;
        var fallen = new List<ushort>();
        for (var member = 0; member < nearest.Alive.Length; member++)
        {
            if (!nearest.Alive[member])
                continue;
            nearest.Alive[member] = false;
            var role = nearest.Roles[member];
            if (role == 0)
                continue;
            fallen.Add(role);
            _roleGroup[role] = null;
            _health[role] = 0;
            _roleFreeAt[role] = now + _roleQuarantine;
            nearest.Roles[member] = 0;
        }
        nearest.LeaderDown = true;
        nearest.Active = false;
        nearest.Defeated = true;
        nearest.CaptainDownAt = null;
        nearest.ReturnAt = DateTimeOffset.MaxValue;
        return fallen;
    }

    /// <summary>A base falls to <paramref name="attackerTeam"/>: the new owner, the old garrison retired, the new one built.</summary>
    private BaseCapture Fall(BaseState state, int attackerTeam, DateTimeOffset now)
    {
        state.Fallen = true;
        var owner = (byte)(attackerTeam + 1);
        if (!state.Definition.IsSupply)
            state.Owner = owner;
        // The old garrison leaves with the base (event 33).
        var retired = new List<ushort>();
        foreach (var other in state.Garrison)
        {
            if (other.Active)
                RetireGroup(other, now, retired);
            other.Defeated = true;
            other.CaptainDownAt = null;
            other.ReturnAt = DateTimeOffset.MaxValue;
        }
        state.Garrison.Clear();
        state.TroopKnockouts = 0;
        ResetTroopSoldiers(Array.IndexOf(_bases, state));
        if (ReservePool) RefillBaseReserve(Array.IndexOf(_bases, state));
        state.KeyDamage = 0;
        var garrison = new List<ushort>();
        if (!state.Definition.IsSupply && !state.Definition.IsFake && GarrisonBuilder is { } build)
        {
            foreach (var source in build(state.Definition, owner))
            {
                var existing = _groups.FirstOrDefault(item => item.Source.ObjectId == source.ObjectId);
                if (existing is not null && existing.Active)
                    RetireGroup(existing, now, retired);
                // The event-6 rebuild re-arms these objects itself, so they need no event 15.
                var fresh = new Group(source);
                if (existing is not null)
                    _groups[_groups.IndexOf(existing)] = fresh;
                else
                    _groups.Add(fresh);
                state.Garrison.Add(fresh);
                garrison.Add(source.ObjectId);
            }
        }
        state.KeyHealth = state.Garrison.Where(item => IsKey(item.Source.Role)).Sum(item => (int)item.Source.LeaderHealth);
        return new BaseCapture(state.Definition.Index, owner, retired) { Garrison = garrison };
    }

    private bool Returns(Group group) =>
        group.PracticeOfficer ||
        group.Source.Role == CampaignUnitRole.Soldier &&
        (group.Source.Base < 0 || group.Source.Base < _bases.Length && _bases[group.Source.Base].Definition.Type == 2 &&
            _bases[group.Source.Base].Garrison.Contains(group) || group.Source.Base >= _bases.Length);

    /// <summary>An NPC attacked or was attacked: its group stays while it fights.</summary>
    public void Engage(ushort role, DateTimeOffset now)
    {
        if (IsWorldId(role) && _roleGroup[role] is { } group)
            group.LastFight = now;
    }

    private void RetireGroup(Group group, DateTimeOffset now, List<ushort> retired)
    {
        for (var member = 0; member < group.Roles.Length; member++)
        {
            var role = group.Roles[member];
            if (role == 0) continue;
            retired.Add(role);
            _roleGroup[role] = null;
            _health[role] = 0;
            _roleFreeAt[role] = now + _roleQuarantine;
            group.Roles[member] = 0;
        }
        group.Active = false;
    }

    private ushort[]? TakeRoles(int count, DateTimeOffset now)
    {
        var roles = new List<ushort>(count);
        foreach (var role in _pool)
        {
            if (roles.Count >= count)
                break;
            if (_roleGroup[role] is null && _roleFreeAt[role] <= now)
                roles.Add(role);
        }
        return roles.Count == count ? [.. roles] : null;
    }

    private static int Distance(Group group, IReadOnlyList<(int X, int Z)> players) =>
        players.Min(player => (int)Math.Sqrt((double)(group.Source.X - player.X) * (group.Source.X - player.X) +
            (double)(group.Source.Z - player.Z) * (group.Source.Z - player.Z)));
}
