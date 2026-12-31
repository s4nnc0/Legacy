using System.Buffers.Binary;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static NpcStatsTestingRule _npcStatsRule = NpcStatsTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseNpcStatsRule(NpcStatsTestingRule rule) => _npcStatsRule = rule;

    public static NpcStatsTestingRule NpcStatsRule => _npcStatsRule;

    public const int NpcStatsDefaultPower = 10;

    public const int LieutenantStatsAttack = 60, LieutenantStatsDefense = 40, NeutralLieutenantDefense = 25;

    /// <summary>The generic lieutenant's weapon.</summary>
    public const ushort GenericLieutenantWeapon = 61;

    public const int NpcStatsTraceLines = 60;

    private const int WorldOverrides = 0x1D7, WorldOverrideLength = 14, FirstWorldPrototype = 2, LastWorldPrototype = 53;
    private const byte NeutralForce = 29, ModeTwentyFirstForce = 26, ModeTwentySecondForce = 27;
    private const int NpcStatGroupLimit = 1024;

    private readonly record struct NpcStatGroup(int Row, int Attack, int Defense, int LeaderSet, int MemberSet);

    private readonly NpcStatsTestingRule _npcStats = _npcStatsRule;
    private int _npcStatsFor = -1;
    private ushort _npcStatsDamage;
    private byte[]? _npcForces;
    private ushort[]? _worldModels;
    private readonly Dictionary<int, NpcStatGroup> _npcStatGroups = [];
    private int _npcStatsOnPlayers, _npcStatsOnPlayersKept, _npcStatsOnNpcs, _npcStatsOnNpcsKept;
    private int _npcStatsLinesOnPlayers, _npcStatsLinesOnNpcs;

    internal bool NpcStatsOn => _npcStats == NpcStatsTestingRule.Retail;

    /// <summary>At a seat's bootstrap.</summary>
    internal void NoteNpcForces(byte firstForce, byte secondForce, IReadOnlyList<ArenaBattleCodec.Entry> entries)
    {
        if (!NpcStatsOn || entries.Count == 0)
            return;
        var world = ArenaBattleCodec.BuildWorld(entries, firstForce, secondForce, Objects, Rules);
        var models = new ushort[(LastWorldPrototype - FirstWorldPrototype + 1) * 2];
        for (var prototype = FirstWorldPrototype; prototype <= LastWorldPrototype; prototype++)
        {
            var record = world.AsSpan(WorldOverrides + (prototype - FirstWorldPrototype) * WorldOverrideLength, WorldOverrideLength);
            models[(prototype - FirstWorldPrototype) * 2] = BinaryPrimitives.ReadUInt16BigEndian(record[2..]);
            models[(prototype - FirstWorldPrototype) * 2 + 1] = BinaryPrimitives.ReadUInt16BigEndian(record[4..]);
        }
        byte[] forces = Rules.Mode == 20 ? [ModeTwentyFirstForce, ModeTwentySecondForce] : [firstForce, secondForce];
        lock (_gate)
        {
            _npcForces = forces;
            _worldModels = models;
            _npcStatGroups.Clear();
        }
    }

    /// <summary>The leader and member models the clients hold for a prototype.</summary>
    private bool NpcModelsOf(ushort prototype, out ushort leader, out ushort member)
    {
        if (prototype is >= FirstWorldPrototype and <= LastWorldPrototype)
        {
            (leader, member) = _worldModels is { } models
                ? (models[(prototype - FirstWorldPrototype) * 2], models[(prototype - FirstWorldPrototype) * 2 + 1])
                : ((ushort)0, (ushort)0);
            return _worldModels is not null;
        }
        return NpcStatTable.TryGetModels(prototype, out leader, out member);
    }

    /// <summary>The stats of a group as the clients resolve them, or null when its leader model is outside 0xB8..0xFD.</summary>
    private NpcStatGroup? StatGroupOf(CampaignNpcSource source)
    {
        if (_npcForces is not { } forces || !NpcStatTable.Loaded)
            return null;
        var key = source.Prototype * 4 + Math.Min((int)source.Team, 3);
        if (!_npcStatGroups.TryGetValue(key, out var group))
        {
            group = ResolveStatGroup(source.Prototype, source.Team, forces);
            if (_npcStatGroups.Count < NpcStatGroupLimit)
                _npcStatGroups[key] = group;
        }
        return group.Row < 0 ? null : group;
    }

    private NpcStatGroup ResolveStatGroup(ushort prototype, byte team, byte[] forces)
    {
        var none = new NpcStatGroup(-1, 0, 0, -1, -1);
        int force = team <= 1 ? forces[team] : team == 2 ? NeutralForce : 0;
        if (!NpcModelsOf(prototype, out var leader, out var member))
            return none;
        // Practice Lu Bu uses the dedicated non-Force selector 0x66 (stat row 50).
        if (prototype == 104 && leader == 0x66 &&
            NpcStatTable.TryGetRow(50, out var practiceAttack, out var practiceDefense, out var practiceSet))
            return new NpcStatGroup(50, practiceAttack, practiceDefense, practiceSet, -1);
        if (!NpcStatTable.IsForceModel(leader))
            return none;
        var row = NpcStatTable.RowOf(leader, force);
        if (!NpcStatTable.TryGetRow(row, out var attack, out var defense, out var leaderSet))
            return none;
        var memberSet = NpcStatTable.TryGetRow(NpcStatTable.RowOf(member, force), out _, out _, out var set) ? set : -1;
        return new NpcStatGroup(row, attack, defense, leaderSet, memberSet);
    }

    /// <summary>The power of the reported move in an action set.</summary>
    private int NpcStatsPower(int set)
    {
        var power = _reportedHit is { } hit && set >= 0 ? BattleMusouPower.Of(set, hit) : -1;
        return power > 0 ? power : NpcStatsDefaultPower;
    }

    /// <summary>The struck player's whole Defense, as a player's hit takes it (DamageToPlayer), with its own base.</summary>
    private bool NpcStatsDefenseOf(int target, out int defense, out bool guarded)
    {
        (defense, guarded) = (0, false);
        if (Find(target) is not { } struck || !BattleWeaponStats.TryGet(struck.WeaponId, out _, out var weapon))
            return false;
        defense = weapon + TemperBonus(target, TemperStat.Defense) + ItemDefense(target) + SacrificeAllyBonus(target) + GearOf(target).Defense;
        var noAttack = 0;
        WithBaseStats(-1, target, ref noAttack, ref defense);
        guarded = _clock() < _defenseUpUntil[target];
        defense = AdvancedDefense(target, guarded ? defense * 2 : defense);
        return true;
    }

    /// <summary>
    /// The attacker's whole Attack, as a player's hit takes it (DamageToPlayer), without its base (DamageToNpc adds that).
    /// </summary>
    private bool NpcStatsAttackOf(int attacker, out int attack, out bool doubled)
    {
        (attack, doubled) = (0, false);
        if (Find(attacker) is not { } striker || !BattleWeaponStats.TryGet(striker.WeaponId, out var weapon, out _))
            return false;
        attack = weapon + TemperBonus(attacker, TemperStat.Attack) + ItemAttack(attacker) + SacrificeAllyBonus(attacker) + GearOf(attacker).Attack;
        doubled = _clock() < _attackUpUntil[attacker];
        attack = AdvancedAttack(attacker, doubled ? attack * 2 : attack);
        return true;
    }

    /// <summary>Above NpcHitsPlayer's DamagePlayer: the hit of a covered NPC on the struck player, taken by DamagePlayer.</summary>
    private void PrepareNpcStatsHit(int target, ushort attackerRole)
    {
        if (_damageRule != DamageTestingRule.Formula)
            return;
        if (_npcs.SourceOfRole(attackerRole) is not { } source || StatGroupOf(source) is not { } group ||
            !NpcStatsDefenseOf(target, out var defense, out var guarded))
        {
            _npcStatsOnPlayersKept++;
            if (NpcStatsTracedOnPlayers) NpcStatsLineOnPlayer($"NPC role {attackerRole} (prototype {_npcs.SourceOfRole(attackerRole)?.Prototype.ToString() ?? "none"}) -> " +
                $"p{target}: {Move()} kept");
            return;
        }
        var leader = _npcs.IsClientLeader(attackerRole);
        var set = leader ? group.LeaderSet : group.MemberSet;
        var power = NpcStatsPower(set);
        var damage = BattleDamage.AfterLife(BattleDamage.Physical(group.Attack, defense, power), _health[target], _maximum[target]);
        ArmNpcStatsHit(target, damage);
        _npcStatsOnPlayers++;
        if (NpcStatsTracedOnPlayers) NpcStatsLineOnPlayer($"NPC role {attackerRole} ({(leader ? "leader" : "member")} of prototype {source.Prototype}, row {group.Row}, " +
            $"Attack {group.Attack}, set {set}, {Move()} power {power}) -> p{target} (Defense {defense}{(guarded ? " x2" : "")}, Life " +
            $"{_health[target]}/{_maximum[target]}): {damage}");
    }

    /// <summary>Above LieutenantHitsPlayer's DamagePlayer: a lieutenant's hit on the struck player, taken by DamagePlayer.</summary>
    private void PrepareLieutenantStatsHit(int target, int master)
    {
        if (_damageRule != DamageTestingRule.Formula)
            return;
        var weapon = Find(master)?.Loadout?.Lieutenant?.Weapon ?? GenericLieutenantWeapon;
        if (!NpcStatTable.TryGetWeapon(weapon, out var weaponAttack, out var set) || !NpcStatsDefenseOf(target, out var defense, out var guarded))
        {
            _npcStatsOnPlayersKept++;
            if (NpcStatsTracedOnPlayers) NpcStatsLineOnPlayer($"p{master}'s lieutenant (weapon {weapon}) -> p{target}: {Move()} kept");
            return;
        }
        var attack = LieutenantStatsAttack + weaponAttack;
        var power = NpcStatsPower(set);
        var damage = BattleDamage.AfterLife(BattleDamage.Physical(attack, defense, power), _health[target], _maximum[target]);
        ArmNpcStatsHit(target, damage);
        _npcStatsOnPlayers++;
        if (NpcStatsTracedOnPlayers) NpcStatsLineOnPlayer($"p{master}'s lieutenant (weapon {weapon}, Attack {attack}, set {set}, {Move()} power {power}) -> " +
            $"p{target} (Defense {defense}{(guarded ? " x2" : "")}, Life {_health[target]}/{_maximum[target]}): {damage}");
    }

    private void ArmNpcStatsHit(int target, int damage)
    {
        _npcStatsFor = target;
        _npcStatsDamage = (ushort)Math.Clamp(damage, 1, ushort.MaxValue);
    }

    /// <summary>In DamagePlayer: the armed hit replaces the damage once.</summary>
    private ushort TakeNpcStatsHit()
    {
        _npcStatsFor = -1;
        return _npcStatsDamage;
    }

    /// <summary>In DamageToNpcBeforeBase, a hit of a known positive power.</summary>
    private ushort NpcStatsDamageOn(int attacker, ushort role, int power, int share, ushort today)
    {
        int defense, life, maximum, clientMaximum;
        string target;
        var master = LieutenantsFight && NpcStatTable.Loaded ? MasterOfRole(role) : -1;
        if (master >= 0)
        {
            defense = LieutenantStatsDefense + (TeamOfMaster(master) == 2 ? NeutralLieutenantDefense : 0);
            (life, maximum, clientMaximum) = (_ltLife[master], LieutenantServerLife, LieutenantMaximum(master));
            target = $"p{master}'s lieutenant (Defense {defense}";
        }
        else if (_npcs.SourceOfRole(role) is { } source && StatGroupOf(source) is { } group && NpcClientMaximumOf(role, source) is var shown)
        {
            (defense, life, maximum, clientMaximum) = (group.Defense, _npcs.HealthOf(role), _npcs.MaximumOf(role), shown);
            target = $"NPC role {role} (prototype {source.Prototype}, row {group.Row}, Defense {defense}";
        }
        else
        {
            _npcStatsOnNpcsKept++;
            if (NpcStatsTracedOnNpcs) NpcStatsLineOnNpc($"p{attacker} -> NPC role {role}: {Move()} power {power}, kept ({today})");
            return today;
        }
        if (!NpcStatsAttackOf(attacker, out var attack, out var doubled) || maximum <= 0 || clientMaximum <= 0)
        {
            _npcStatsOnNpcsKept++;
            if (NpcStatsTracedOnNpcs) NpcStatsLineOnNpc($"p{attacker} -> NPC role {role}: {Move()} power {power}, kept ({today})");
            return today;
        }
        var client = Math.Max(1, (int)Math.Floor(BattleDamage.CorrectedAttack(attack) / Math.Max(1, defense) * power));
        client = BattleDamage.AfterLife(BattleElementDamage.Apply(client, share), life, maximum);
        var server = maximum > clientMaximum ? (client * maximum + clientMaximum - 1) / clientMaximum : client;
        var damage = (ushort)Math.Clamp(server, 1, ushort.MaxValue);
        _npcStatsOnNpcs++;
        if (NpcStatsTracedOnNpcs) NpcStatsLineOnNpc($"p{attacker} (Attack {attack}{(doubled ? " x2" : "")}) -> {target}, Life {life}/{maximum}, client {clientMaximum}): " +
            $"{Move()} power {power}{(share > 0 ? $", element +{share}/1000" : "")}, {client} -> server {damage}");
        return damage;
    }

    /// <summary>
    /// The Life maximum the clients hold for the role, as its bar is sent (ShownLife): the short bar's, else its prototype's.
    /// </summary>
    private ushort NpcClientMaximumOf(ushort role, CampaignNpcSource source)
    {
        var leader = _npcs.IsClientLeader(role);
        if (ShortBars.Count > 0 && ShortBars.Contains(source.Prototype))
            return OfficerLifeBars.ClientMaximum(leader);
        var baseLife = ClientBaseOf(source.Prototype);
        return baseLife == 0 ? (ushort)0 : NpcClientLife.MaximumOf(baseLife, leader);
    }

    /// <summary>A line of an NPC's or a lieutenant's hit on a player is still written (its text is built only then).</summary>
    private bool NpcStatsTracedOnPlayers => _npcStatsLinesOnPlayers < NpcStatsTraceLines;

    /// <summary>A line of a player's hit on an NPC or a lieutenant is still written.</summary>
    private bool NpcStatsTracedOnNpcs => _npcStatsLinesOnNpcs < NpcStatsTraceLines;

    private void NpcStatsLineOnPlayer(string line)
    {
        _npcStatsLinesOnPlayers++;
        AuthorityLine($"npc stats: {line} [stats {_npcStatsOnPlayers} / kept {_npcStatsOnPlayersKept}].");
    }

    private void NpcStatsLineOnNpc(string line)
    {
        _npcStatsLinesOnNpcs++;
        AuthorityLine($"npc stats: {line} [stats {_npcStatsOnNpcs} / kept {_npcStatsOnNpcsKept}].");
    }

    /// <summary>The start line, with what keeps the rule from its effect.</summary>
    internal static string NpcStatsStartLine(NpcStatsTestingRule rule, DamageTestingRule damage, OfficerBarTestingRule officerBars) =>
        rule != NpcStatsTestingRule.Retail
            ? "NPC stats: Off (an NPC's or a lieutenant's hit takes a sixteenth of the player's Life maximum without the gear's Life, " +
              "a player's hit on them 400 x power / 10)."
            : "NPC stats: Retail (troops, captains, base guards and named Force officers by " + NpcStatTable.Describe() +
              "; lieutenants Attack 60 + their weapon, Defense 40; an NPC's hit: its Attack against the player's whole Defense, a " +
              "player's hit: the player's whole Attack against the NPC's Defense in the client's Life scale" +
              (damage == DamageTestingRule.Formula ? "" : "; no effect: damage is flat") +
              (NpcStatTable.Loaded ? "" : "; no effect: the table is missing, every NPC hit unchanged") +
              (officerBars == OfficerBarTestingRule.Long ? "; officerBars long: an officer's client Life is the server's" : "") + ").";
}
