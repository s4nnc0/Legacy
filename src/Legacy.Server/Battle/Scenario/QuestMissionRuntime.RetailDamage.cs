using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    /// <summary>
    /// At most this many lines each way (the player's hits, the hits on the player) a battle, the formula's and the kept alike.
    /// </summary>
    internal const int RetailDamageTraceLines = 60;

    private PveRetailSides? _retailSides;
    private ClientHitDetail? _retailHit;
    private string _retailTag = "Battle";
    private bool _retailForceWarned;
    private int _retailOnNpcs, _retailOnNpcsKept, _retailOnPlayer, _retailOnPlayerKept, _retailLinesOnNpcs, _retailLinesOnPlayer;

    internal PveRetailSides? RetailSides => _retailSides;

    /// <summary>The counts of the hits by the formula and kept, each way.</summary>
    internal (int OnNpcs, int OnNpcsKept, int OnPlayer, int OnPlayerKept) RetailDamageCounts =>
        (_retailOnNpcs, _retailOnNpcsKept, _retailOnPlayer, _retailOnPlayerKept);

    /// <summary>The trace lines written each way.</summary>
    internal (int OnNpcs, int OnPlayer) RetailTraceLines => (_retailLinesOnNpcs, _retailLinesOnPlayer);

    /// <summary>The battle's sides of the hits, taken from its bootstrap (null: every hit, one WARN line).</summary>
    internal void UseRetailDamage(PveRetailSides? sides, long connectionId)
    {
        _retailSides = sides;
        _retailTag = $"Battle[{connectionId}]";
        if (sides is null)
            ConsoleLog.Warning($"{_retailTag} quest {_battle.Task} hits: the bootstrap, its NPC stat file (wire 71) or the weapon's row is not the " +
                "server's; every hit 400 / 120 unchanged.");
        else
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} hits: {sides.Describe()}.");
    }

    /// <summary>The move of the hit about to be judged (the report's motion and attack id).</summary>
    internal void NoteRetailHit(ClientHitDetail? hit) => _retailHit = hit;

    internal bool TrySetTemperLevel(TemperStat stat, int level) => _retailSides?.TrySetLevel(stat, level) ?? false;

    /// <summary>The battle's level of <paramref name="stat"/> (0 without sides).</summary>
    internal int TemperLevelOf(TemperStat stat) => _retailSides?.LevelOf(stat) ?? 0;

    /// <summary>
    /// A role's body as the battle holds it: its prototype, authored object, whether it is a member (not the leader), its Life.
    /// </summary>
    internal (ushort Prototype, ushort AuthoredObject, bool Member, ushort Life) BodyOf(byte role) =>
        role < 128 ? (_prototypeOf[role], _objectOf[role], _member[role], _life[role]) : default;

    private ClientHitDetail? TakeRetailHit()
    {
        var hit = _retailHit;
        _retailHit = null;
        return hit;
    }

    /// <summary>The Life left after a taken hit; −1 when the player's move deals nothing (power 0: the hit is not taken).</summary>
    private int RetailRemaining(byte attacker, byte target, bool friendly, ClientHitDetail? hit, int today)
    {
        if (_retailSides is not { } sides)
            return today;
        return friendly ? RetailOnEnemy(sides, target, hit, today) : RetailOnPlayer(sides, attacker, hit, today);
    }

    private int RetailOnEnemy(PveRetailSides sides, byte target, ClientHitDetail? hit, int today)
    {
        if (target == CommanderRole)
            return KeptOnEnemy(target, hit, "the commander has no Force row", today);
        var prototype = _prototypeOf[target];
        if (sides.GroupOf(prototype, _objectOf[target], out var why) is not { } group)
            return KeptOnEnemy(target, hit, why, today);
        var leader = !_member[target];
        var shown = AtMoraleOf(target, sides.ClientMaximumOf(prototype, leader));
        if (shown == 0)
            return KeptOnEnemy(target, hit, $"prototype {prototype} has no base Life", today);
        var player = sides.Player;
        var power = PveDamage.PlayerPowerOf(player.ActionSet, hit);
        if (power < 0)
            return KeptOnEnemy(target, hit, "the move's power is not known", today);
        var maximum = leader ? LeaderLife : MemberLife;
        var life = _life[target];
        var client = PveDamage.PlayerOnNpc(player.Attack, group.Defense, power, life, maximum);
        var server = PveDamage.ToServer(client, maximum, shown);
        _retailOnNpcs++;
        if (_retailLinesOnNpcs < RetailDamageTraceLines)
        {
            _retailLinesOnNpcs++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} hit: p0 (Attack {player.Attack}, set {player.ActionSet}) -> role {target} (prototype " +
                $"{prototype} {(leader ? "leader" : "member")}, object {_objectOf[target]}, row {group.Row}, Defense {group.Defense}, Life {life}/{maximum}, " +
                $"client {shown}): {Move(hit)} power {power}, {client} -> server {server} [formula {_retailOnNpcs} / kept {_retailOnNpcsKept}].");
        }
        // A move of power 0 deals nothing (PveDamage.PlayerOnNpc): the body keeps its Life and the client is sent nothing.
        return power == 0 ? -1 : Math.Max(0, life - server);
    }

    private int RetailOnPlayer(PveRetailSides sides, byte attacker, ClientHitDetail? hit, int today)
    {
        if (attacker == CommanderRole)
            return KeptOnPlayer(attacker, hit, "the commander has no Force row", today);
        var prototype = _prototypeOf[attacker];
        if (sides.GroupOf(prototype, _objectOf[attacker], out var why) is not { } group)
            return KeptOnPlayer(attacker, hit, why, today);
        var leader = !_member[attacker];
        var set = leader ? group.LeaderSet : group.MemberSet;
        var power = PveDamage.NpcPowerOf(set, hit);
        var player = sides.Player;
        var life = _life[TutorialStageCodec.PlayerRole];
        var client = PveDamage.NpcOnPlayer(group.Attack, player.Defense, power, life, TutorialStageCodec.InitialHealth);
        var server = PveDamage.ToServer(client, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum);
        _retailOnPlayer++;
        if (_retailLinesOnPlayer < RetailDamageTraceLines)
        {
            _retailLinesOnPlayer++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} hit: role {attacker} (prototype {prototype} {(leader ? "leader" : "member")}, object " +
                $"{_objectOf[attacker]}, row {group.Row}, Attack {group.Attack}, set {set}) -> p0 (Defense {player.Defense}, Life {life}/" +
                $"{TutorialStageCodec.InitialHealth}, client {TutorialPlayerHealth.NativeMaximum}): {Move(hit)} power {power}, {client} -> server {server} " +
                $"[formula {_retailOnPlayer} / kept {_retailOnPlayerKept}].");
        }
        return Math.Max(0, life - server);
    }

    private int KeptOnEnemy(byte target, ClientHitDetail? hit, string why, int today)
    {
        _retailOnNpcsKept++;
        WarnForce(why);
        if (_retailLinesOnNpcs < RetailDamageTraceLines)
        {
            _retailLinesOnNpcs++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} hit: p0 -> role {target}: {Move(hit)} {why}, kept ({_life[target] - today}) " +
                $"[formula {_retailOnNpcs} / kept {_retailOnNpcsKept}].");
        }
        return today;
    }

    private int KeptOnPlayer(byte attacker, ClientHitDetail? hit, string why, int today)
    {
        _retailOnPlayerKept++;
        WarnForce(why);
        if (_retailLinesOnPlayer < RetailDamageTraceLines)
        {
            _retailLinesOnPlayer++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} hit: role {attacker} -> p0: {Move(hit)} {why}, kept " +
                $"({_life[TutorialStageCodec.PlayerRole] - today}) [formula {_retailOnPlayer} / kept {_retailOnPlayerKept}].");
        }
        return today;
    }

    /// <summary>One WARN a battle for a group in a Force outside 0..29.</summary>
    private void WarnForce(string why)
    {
        if (_retailForceWarned || !why.StartsWith("Force ", StringComparison.Ordinal))
            return;
        _retailForceWarned = true;
        ConsoleLog.Warning($"{_retailTag} quest {_battle.Task} hits: {why}; the hits of such groups stay 400 / 120.");
    }

    /// <summary>
    /// Event 37's Life of a body the formula judges: the server's 1600 / 800 onto the client's own maximum, rounded up; null otherwise.
    /// </summary>
    private ushort? RetailHealthWire(byte role, ushort life)
    {
        if (_retailSides is not { } sides || role is < FirstEnemyRole or > LastEnemyRole ||
            sides.GroupOf(_prototypeOf[role], _objectOf[role], out _) is null)
            return null;
        var leader = !_member[role];
        var shown = AtMoraleOf(role, sides.ClientMaximumOf(_prototypeOf[role], leader));
        if (shown == 0)
            return null;
        var maximum = leader ? LeaderLife : MemberLife;
        return checked((ushort)((life * shown + maximum - 1) / maximum));
    }

    private static string Move(ClientHitDetail? hit) => hit is not { } detail ? "no detail,"
        : detail.AttackId < ClientHitDetail.NoAttack ? $"motion {detail.Motion} attack {detail.AttackId},"
        : $"motion {detail.Motion} melee,";
}
