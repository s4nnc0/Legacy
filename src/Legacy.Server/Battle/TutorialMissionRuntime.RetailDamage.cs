using System.Buffers.Binary;
using Legacy.Server.Battle.Scenario;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle;

internal sealed class TutorialRetailDamage
{
    private const int HeadLength = 33;
    private const int FirstWorldPrototype = 2, LastWorldPrototype = 53, WorldOverrideLength = 14;
    private const int FirstForceWire = 0, SecondForceWire = 6;

    private readonly ushort[] _world;
    private readonly Func<ushort, ushort> _loadDataBase;

    private TutorialRetailDamage(PveDamage.Fighter player, byte firstForce, byte secondForce, ushort[] world, Func<ushort, ushort> loadDataBase)
    {
        Player = player;
        FirstForce = firstForce;
        SecondForce = secondForce;
        _world = world;
        _loadDataBase = loadDataBase;
    }

    public PveDamage.Fighter Player { get; }

    /// <summary>The Force of team 0 (the player's) and of team 1 (the enemies'), as the bootstrap gave them.</summary>
    public byte FirstForce { get; }
    public byte SecondForce { get; }

    /// <summary>
    /// The sides of an attempt from its bootstrap <paramref name="bootstrap"/> (the bytes the client was sent) and the character.
    /// </summary>
    public static TutorialRetailDamage? Of(ReadOnlySpan<byte> bootstrap, Character character, byte officer, Func<ushort, ushort> loadDataBase)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(loadDataBase);
        if (!TrySections(bootstrap, out var participant, out var configuration, out var world) ||
            StatTableIndexOf(configuration[StatTableWire]) != NpcStatTableIndex)
            return null;
        var copy = character.Weapons.SingleOrDefault(item => item.Id == character.EquippedWeaponInstanceId);
        var weapon = copy?.CatalogId ?? character.WeaponId;
        var item = BinaryPrimitives.ReadUInt16BigEndian(participant[ArenaBattleCodec.RecordSpecialItemOffset..]);
        if (PveDamage.FighterOf(weapon, character.Gender, copy, officer, specialItem: item) is not { } player)
            return null;
        var models = new ushort[(LastWorldPrototype - FirstWorldPrototype + 1) * 3];
        for (var prototype = FirstWorldPrototype; prototype <= LastWorldPrototype; prototype++)
        {
            var record = world.Slice(TutorialBattleBootstrapCodec.WorldNpcOverridesOffset + (prototype - FirstWorldPrototype) * WorldOverrideLength,
                WorldOverrideLength);
            for (var word = 0; word < 3; word++)
                models[(prototype - FirstWorldPrototype) * 3 + word] = BinaryPrimitives.ReadUInt16BigEndian(record[(2 * word)..]);
        }
        return new TutorialRetailDamage(player, configuration[FirstForceWire], configuration[SecondForceWire], models, loadDataBase);
    }

    /// <summary>The NPC stat file the client reads for a battle: configuration wire 71 − 1 when it is 1..10, else the index 3.</summary>
    public static int StatTableIndexOf(byte wire71) => wire71 is >= 1 and <= 10 ? wire71 - 1 : NpcStatTableIndex;

    /// <summary>The client's index of LoadData/0002/09000004.bin, the file <see cref="NpcStatTable"/> loads.</summary>
    public const int NpcStatTableIndex = 3;

    /// <summary>The configuration's wire that picks the NPC stat file.</summary>
    public const int StatTableWire = 71;

    /// <summary>The participant record, the configuration and the world of a First Battle bootstrap, by its own section lengths.</summary>
    private static bool TrySections(ReadOnlySpan<byte> bootstrap, out ReadOnlySpan<byte> participant, out ReadOnlySpan<byte> configuration,
        out ReadOnlySpan<byte> world)
    {
        participant = configuration = world = default;
        if (bootstrap.Length != TutorialBattleBootstrapCodec.PacketLength ||
            BinaryPrimitives.ReadUInt16BigEndian(bootstrap) != (ushort)BattleOpcode.Bootstrap)
            return false;
        var at = HeadLength;
        ReadOnlySpan<byte> Section(ReadOnlySpan<byte> packet, int expected)
        {
            if (at + 2 > packet.Length || BinaryPrimitives.ReadUInt16BigEndian(packet[at..]) != expected || at + 2 + expected > packet.Length)
                return default;
            var section = packet.Slice(at + 2, expected);
            at += 2 + expected;
            return section;
        }
        participant = Section(bootstrap, TutorialBattleBootstrapCodec.ParticipantLength);
        configuration = Section(bootstrap, TutorialBattleBootstrapCodec.ConfigurationLength);
        world = Section(bootstrap, TutorialBattleBootstrapCodec.WorldLength);
        return participant.Length == TutorialBattleBootstrapCodec.ParticipantLength &&
            configuration.Length == TutorialBattleBootstrapCodec.ConfigurationLength &&
            world.Length == TutorialBattleBootstrapCodec.WorldLength && at == bootstrap.Length;
    }

    /// <summary>The leader and member models of a prototype as the client holds them.</summary>
    public bool ModelsOf(ushort prototype, out ushort leader, out ushort member)
    {
        if (prototype is >= FirstWorldPrototype and <= LastWorldPrototype)
        {
            leader = _world[(prototype - FirstWorldPrototype) * 3 + 1];
            member = _world[(prototype - FirstWorldPrototype) * 3 + 2];
            return true;
        }
        return NpcStatTable.TryGetModels(prototype, out leader, out member);
    }

    /// <summary>The group of a prototype on team 1 (the Force of configuration wire 6); null without a Force row.</summary>
    public PveDamage.Group? EnemyGroupOf(ushort prototype) =>
        ModelsOf(prototype, out var leader, out var member) ? PveDamage.GroupOf(leader, member, SecondForce) : null;

    /// <summary>The prototype's base Life the client holds: the world's word 0 for 2..53, else LoadData/0002/00000004.bin's.</summary>
    public ushort BaseLifeOf(ushort prototype) => prototype is >= FirstWorldPrototype and <= LastWorldPrototype
        ? _world[(prototype - FirstWorldPrototype) * 3]
        : _loadDataBase(prototype);

    /// <summary>
    /// The client's maximum of a body at morale 2 (×1): the base for the leader, ⌊3 × base / 4⌋ (at least 1) for a member; 0 unknown.
    /// </summary>
    public ushort ClientMaximumOf(ushort prototype, bool leader) =>
        BaseLifeOf(prototype) is var life and > 0 ? NpcClientLife.MaximumOf(life, leader) : (ushort)0;

    /// <summary>The line of the attempt's start.</summary>
    public string Describe() =>
        $"the player Attack {Player.Attack}, Defense {Player.Defense} ({OfficerBonus.Describe(Player.Officer)}), moves of set {Player.ActionSet}; " +
        $"the enemies' Force {SecondForce}";

    /// <summary>The Officer whose bonus counts: the shown Officer of the character's progress, else the ruler of its force.</summary>
    public static byte OfficerFor(IGameRepository repository, int accountId, int characterId, byte force) =>
        OfficerBonus.OfficerOf(ProgressSnapshot.Read(repository, accountId, characterId).Officer, force);

    /// <summary>
    /// A prototype's base Life in LoadData/0002/00000004.bin as the process holds it (the layouts of the start); 0 unknown.
    /// </summary>
    public static ushort LoadDataBaseOf(ushort prototype) =>
        Game.CampaignRoomProtocol.Layouts.TryGetPrototype(prototype, out var found) ? found.BaseHealth : (ushort)0;

    /// <summary>
    /// The sides of an attempt at its bootstrap: <see cref="Of"/> with the character's Officer (one read of its progress) and the layouts'
    /// base Life.
    /// </summary>
    public static TutorialRetailDamage? For(byte[] bootstrap, Character character, IGameRepository repository, int accountId, int characterId)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(repository);
        try
        {
            return Of(bootstrap, character, OfficerFor(repository, accountId, characterId, character.Force), LoadDataBaseOf);
        }
        catch (Exception exception) when (!Game.PeerCompanions.IsFatal(exception))
        {
            ConsoleLog.Warning($"First Battle hits: the sides of character {characterId} were not taken ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); every hit 400 / 120 unchanged.");
            return null;
        }
    }

    /// <summary>The start line under retail: the table the hits read, or why every hit stays.</summary>
    public static string StartLine() =>
        "First Battle hits: Retail (the NPC stats of " + NpcStatTable.Describe() + ": the player's Attack (weapon, temper, Basic, " +
        "the Officer's battle bonus) against a soldier group's Defense, a soldier's Attack against the player's corrected Defense, " +
        "each times the move's power, in the client's Life scale; the captain and the hits between NPCs 400 / 120" +
        (NpcStatTable.Loaded ? "" : "; no effect: the table is missing, every hit 400 / 120") + ").";
}

/// <summary>The First Battle's hits under retail (<see cref="TutorialRetailDamage"/>, <see cref="PveDamage"/>).</summary>
internal sealed partial class TutorialMissionRuntime
{
    /// <summary>At most this many lines each way (the player's hits, the hits on the player) an attempt.</summary>
    internal const int RetailDamageTraceLines = 60;

    private TutorialRetailDamage? _retailDamage;
    private ClientHitDetail? _retailHit;
    private string _retailTag = "Battle";
    private int _retailOnNpcs, _retailOnNpcsKept, _retailOnPlayer, _retailOnPlayerKept, _retailLinesOnNpcs, _retailLinesOnPlayer;

    internal TutorialRetailDamage? RetailDamage => _retailDamage;

    /// <summary>The counts of the hits by the formula and kept, each way.</summary>
    internal (int OnNpcs, int OnNpcsKept, int OnPlayer, int OnPlayerKept) RetailDamageCounts =>
        (_retailOnNpcs, _retailOnNpcsKept, _retailOnPlayer, _retailOnPlayerKept);

    /// <summary>The attempt's sides of the hits, taken from its bootstrap (null: every hit).</summary>
    internal void UseRetailDamage(TutorialRetailDamage? damage, long connectionId)
    {
        _retailDamage = damage;
        _retailTag = $"Battle[{connectionId}]";
        if (damage is null)
            ConsoleLog.Warning($"{_retailTag} First Battle hits: the bootstrap, its NPC stat file (wire 71) or the weapon's row is not the " +
                "server's; every hit 400 / 120 unchanged.");
        else
            ConsoleLog.Info($"{_retailTag} First Battle hits: {damage.Describe()}.");
    }

    /// <summary>The move of the hit about to be judged (the report's motion and attack id).</summary>
    internal void NoteRetailHit(ClientHitDetail? hit) => _retailHit = hit;

    /// <summary>
    /// The Life left after an accepted hit: the player's on a soldier with a Force row and an NPC's of such a group on the player by the
    /// formula.
    /// </summary>
    private int RetailRemaining(byte attacker, byte target, int today)
    {
        var hit = _retailHit;
        _retailHit = null;
        if (attacker == 0 && _activeEnemies[target])
            return RetailOnEnemy(target, hit, today);
        if (target == 0 && _activeEnemies[attacker])
            return RetailOnPlayer(attacker, hit, today);
        return today;
    }

    private int RetailOnEnemy(byte target, ClientHitDetail? hit, int today)
    {
        if (_retailDamage is not { } damage || _enemyIdentities[target] is not { } enemy)
            return KeptOnEnemy(target, hit, "no sides", today);
        var prototype = PrototypeOf(enemy);
        var leader = enemy.Member == 0;
        if (damage.EnemyGroupOf(prototype) is not { } group)
            return KeptOnEnemy(target, hit, $"prototype {prototype} has no Force row", today);
        var power = PveDamage.PlayerPowerOf(damage.Player.ActionSet, hit);
        if (power < 0)
            return KeptOnEnemy(target, hit, "the move's power is not known", today);
        var maximum = leader ? TutorialStageCodec.InitialHealth : TutorialOpeningSquads.SubordinateLogicalHealth;
        var shown = damage.ClientMaximumOf(prototype, leader);
        // The retail waves: the maximum the client holds at the enemies' morale.
        if (_retailWaves) shown = checked((ushort)TutorialRetailWaves.MaximumAt(_retailEnemyMorale, shown));
        if (shown == 0)
            return KeptOnEnemy(target, hit, $"prototype {prototype} has no base Life", today);
        var life = _health[target];
        var client = PveDamage.PlayerOnNpc(damage.Player.Attack, group.Defense, power, life, maximum);
        var server = PveDamage.ToServer(client, maximum, shown);
        var remaining = Math.Max(0, life - server);
        _retailOnNpcs++;
        if (_retailLinesOnNpcs < RetailDamageTraceLines)
        {
            _retailLinesOnNpcs++;
            ConsoleLog.Info($"{_retailTag} First Battle hit: p0 (Attack {damage.Player.Attack}, set {damage.Player.ActionSet}) -> role {target} " +
                $"(prototype {prototype} {(leader ? "leader" : "member")}, row {group.Row}, Defense {group.Defense}, Life {life}/{maximum}, client {shown}): " +
                $"{Move(hit)} power {power}, {client} -> server {server} [formula {_retailOnNpcs} / kept {_retailOnNpcsKept}].");
        }
        return remaining;
    }

    private int RetailOnPlayer(byte attacker, ClientHitDetail? hit, int today)
    {
        if (_retailDamage is not { } damage || _enemyIdentities[attacker] is not { } enemy)
            return KeptOnPlayer(attacker, hit, "no sides", today);
        var prototype = PrototypeOf(enemy);
        var leader = enemy.Member == 0;
        if (damage.EnemyGroupOf(prototype) is not { } group)
            return KeptOnPlayer(attacker, hit, $"prototype {prototype} has no Force row", today);
        var set = leader ? group.LeaderSet : group.MemberSet;
        var power = PveDamage.NpcPowerOf(set, hit);
        var life = _health[0];
        var client = PveDamage.NpcOnPlayer(group.Attack, damage.Player.Defense, power, life, TutorialStageCodec.InitialHealth);
        var server = PveDamage.ToServer(client, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum);
        var remaining = Math.Max(RetailPlayerFloor, life - server);
        _retailOnPlayer++;
        if (_retailLinesOnPlayer < RetailDamageTraceLines)
        {
            _retailLinesOnPlayer++;
            ConsoleLog.Info($"{_retailTag} First Battle hit: role {attacker} (prototype {prototype} {(leader ? "leader" : "member")}, row {group.Row}, " +
                $"Attack {group.Attack}, set {set}) -> p0 (Defense {damage.Player.Defense}, Life {life}/{TutorialStageCodec.InitialHealth}, client " +
                $"{TutorialPlayerHealth.NativeMaximum}): {Move(hit)} power {power}, {client} -> server {server} [formula {_retailOnPlayer} / kept {_retailOnPlayerKept}].");
        }
        return remaining;
    }

    private int KeptOnEnemy(byte target, ClientHitDetail? hit, string why, int today)
    {
        _retailOnNpcsKept++;
        // An attempt without its sides was named once at its bootstrap (UseRetailDamage); its hits are only counted.
        if (_retailDamage is not null && _retailLinesOnNpcs < RetailDamageTraceLines)
        {
            _retailLinesOnNpcs++;
            ConsoleLog.Info($"{_retailTag} First Battle hit: p0 -> role {target}: {Move(hit)} {why}, kept ({_health[target] - today}) " +
                $"[formula {_retailOnNpcs} / kept {_retailOnNpcsKept}].");
        }
        return today;
    }

    private int KeptOnPlayer(byte attacker, ClientHitDetail? hit, string why, int today)
    {
        _retailOnPlayerKept++;
        if (_retailDamage is not null && _retailLinesOnPlayer < RetailDamageTraceLines)
        {
            _retailLinesOnPlayer++;
            ConsoleLog.Info($"{_retailTag} First Battle hit: role {attacker} -> p0: {Move(hit)} {why}, kept ({_health[0] - today}) " +
                $"[formula {_retailOnPlayer} / kept {_retailOnPlayerKept}].");
        }
        return today;
    }

    /// <summary>The authored prototype of an enemy body: the template of its object's spawn (CAPF entry 740).</summary>
    private ushort PrototypeOf(TutorialEnemyIdentity enemy) =>
        TutorialStageCodec.SpawnForRole(_objectRoles[enemy.AuthoredObject]).TemplateId;

    private static string Move(ClientHitDetail? hit) => hit is not { } detail ? "no detail,"
        : detail.AttackId < ClientHitDetail.NoAttack ? $"motion {detail.Motion} attack {detail.AttackId},"
        : $"motion {detail.Motion} melee,";
}
