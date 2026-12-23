using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary><see cref="BurnPathsTestingRule"/>: an NPC lit by the fire hit of an NPC or of a lieutenant.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The rule of every match started afterwards (testing.burnPaths, set once at start).</summary>
    public static void UseBurnPathsRule(BurnPathsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.burnPaths must be off or hits.");
        BurnPathsRule = rule;
    }

    public static BurnPathsTestingRule BurnPathsRule { get; private set; } = BurnPathsTestingRule.Off;

    private readonly BurnPathsTestingRule _burnPaths = BurnPathsRule;

    /// <summary>This match lights NPCs from the hits of NPCs and lieutenants: the rule is hits and burn is not off.</summary>
    private bool BurnPathsOn => _burnPaths != BurnPathsTestingRule.Off && BurnOn;

    /// <summary>The lines of refused and not judged hits a match writes at most (queued, written after the match lock).</summary>
    public const int BurnPathsTraceLines = 100;

    /// <summary>The NPC roles whose last burn an NPC's or a lieutenant's hit lit (null under off).</summary>
    private readonly bool[]? _pathsBurns = BurnPathsRule == BurnPathsTestingRule.Off ? null : new bool[NpcIds.Capacity];
    private bool _pathsLighting;
    private int _pathsBurnLines;
    private int _pathsLines;
    private int _pathsNpcLit;
    private int _pathsLieutenantLit;
    private int _pathsAgain;
    private int _pathsNotOwner;
    private int _pathsFrozen;
    private int _pathsGuarded;
    private int _pathsNotJudged;
    private int _pathsFell;

    /// <summary>The start line of testing.burnPaths; none under off.</summary>
    public static string? BurnPathsStartLine(BurnPathsTestingRule rule, BurnTestingRule burn)
    {
        if (rule == BurnPathsTestingRule.Off)
            return null;
        if (burn == BurnTestingRule.Off)
            return $"Burn paths: {rule} (no effect: burn is off).";
        var motions = BattleHitFire.TableFire is { } fire
            ? $"fire in all {BattleHitFire.NpcSets.Length} at motions {fire.NpcMotions} and {fire.Attacks} fire attack records"
            : "no ACTT: no hit is judged";
        var weapons = BattleHitFire.Loaded ? $"{BattleHitFire.Weapons} weapon rows" : "no weapon rows: no lieutenant's hit is judged";
        return $"Burn paths: {rule} (a fire hit of an NPC or a lieutenant on an NPC lights it as a player's does: its owner's report " +
            "with bit 0, not frozen by its owner's C2S 16, not guarding; fire when every action set the attacker can have makes the move " +
            $"fire: an NPC's {BattleHitFire.NpcSets.Length} sets ({motions}), a lieutenant's weapon set ({weapons}); a carrier row or one " +
            $"the sets disagree on is not judged; a fall to such a hit ends the burn before event 7; at most {BurnPathsTraceLines} lines of " +
            "refused and not judged hits).";
    }

    /// <summary>A burn of the role starts now: by such a hit or by another way.</summary>
    private void NotePathsBurn(ushort role)
    {
        if (_pathsBurns is { } paths)
            paths[role] = _pathsLighting;
    }

    /// <summary>One more line of the burn of an actor, within the limit its kind of burn has.</summary>
    private bool BurnLineOf(int index) => _pathsBurns is { } paths && paths[index]
        ? _pathsBurnLines < BurnTraceLines && _pathsBurnLines++ < BurnTraceLines
        : BurnLine();

    private bool PathsLine() => _pathsLines < BurnPathsTraceLines && _pathsLines++ < BurnPathsTraceLines;

    /// <summary>An accepted NPC hit on an NPC role, before its event 37 (and 7).</summary>
    private void BurnFromNpcHit(int reporter, WorldHit combat, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound) =>
        BurnFromPath(reporter, combat.TargetId, fell, BattleHitFire.NpcSets, -1, combat.AttackerId, now, outbound);

    /// <summary>An accepted hit of <paramref name="master"/>'s lieutenant on an NPC role, before its event 37 (and 7).</summary>
    private void BurnFromLieutenantHit(int reporter, int master, ushort role, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        Span<int> sets = stackalloc int[2];
        var count = BattleHitFire.SetsOfWeapon(LieutenantWeapon(master), sets);
        BurnFromPath(reporter, role, fell, sets[..count], master, LieutenantRoleOf(master), now, outbound);
    }

    /// <summary>
    /// The lieutenant's weapon: the chosen lieutenant's (the link carries it), else the client's generic one (Twin Sabers, weapon 61).
    /// </summary>
    private ushort LieutenantWeapon(int master) => Find(master)?.Loadout?.Lieutenant?.Weapon ?? GenericLieutenantWeapon;

    private string PathAttacker(int master, ushort attackerRole) =>
        master >= 0 ? $"p{master}'s lieutenant (weapon {LieutenantWeapon(master)})" : $"NPC role {attackerRole}";

    private void BurnFromPath(int reporter, ushort role, bool fell, ReadOnlySpan<int> sets, int master, ushort attackerRole, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (fell)
        {
            if (!_burning[role])
                return;
            _pathsFell++;
            EndBurn(role, BurnEnd.Fell, $"fell to {PathAttacker(master, attackerRole)}'s hit", now, outbound, life: false);
            return;
        }
        if (_reportedHit is not { } hit || (hit.Flags & ElementHitFlag) == 0 || CounterWithoutElement(hit.Flags))
            return;
        var (verdict, why) = BattleHitFire.Judge(sets, hit);
        if (verdict == BattleHitFire.Verdict.None)
            return;
        var line = _pathsBurnLines < BurnTraceLines || _pathsLines < BurnPathsTraceLines;
        var how = line ? $"{PathAttacker(master, attackerRole)} {Move()} flags 0x{hit.Flags:X2}" : "";
        if (verdict == BattleHitFire.Verdict.NotJudged)
        {
            _pathsNotJudged++;
            if (PathsLine())
                AuthorityLine($"burn not judged on NPC role {role} ({how}): {why}.");
            return;
        }
        how = line ? $"{how}, fire: {why}" : "";
        string? refusal = null;
        if (_npcOwner[role] != reporter)
        {
            _pathsNotOwner++;
            refusal = $"p{reporter} does not own it now";
        }
        else if (_npcElementStateOwner[role] == reporter && (_npcElementState[role] & FrozenElementState) != 0)
        {
            _pathsFrozen++;
            refusal = $"frozen (C2S 16 state {_npcElementState[role]})";
        }
        else if (_motionKnown[role] && BattleHitStun.GuardsInAnySet(_lastMotion[role]))
        {
            _pathsGuarded++;
            refusal = $"guarding (motion {_lastMotion[role]})";
        }
        if (refusal is not null)
        {
            if (PathsLine())
                AuthorityLine($"no burn on NPC role {role} ({how}): {refusal}.");
            return;
        }
        var (starts, again) = (_burnNpcStarts, _burnAgain);
        _pathsLighting = true;
        IgniteNpc(role, reporter, how, now, outbound);
        _pathsLighting = false;
        if (_burnNpcStarts > starts && master >= 0) _pathsLieutenantLit++;
        else if (_burnNpcStarts > starts) _pathsNpcLit++;
        else if (_burnAgain > again) _pathsAgain++;
    }

    /// <summary>
    /// One line at the end of a match whose NPC or lieutenant hits lit, ended or were refused a burn (queued; after the lock).
    /// </summary>
    private void LogBurnPathsSummary()
    {
        if (_pathsNpcLit + _pathsLieutenantLit + _pathsAgain + _pathsNotOwner + _pathsFrozen + _pathsGuarded + _pathsNotJudged + _pathsFell == 0)
            return;
        AuthorityLine($"burn paths ({_burnPaths}): {_pathsNpcLit} NPC roles lit by NPC hits, {_pathsLieutenantLit} by lieutenant hits, " +
            $"{_pathsAgain} lit again while burning; not lit: {_pathsNotOwner} not the owner's report, {_pathsFrozen} frozen, {_pathsGuarded} " +
            $"guarding, {_pathsNotJudged} not judged; {_pathsFell} burns ended by a fall to such a hit.");
    }
}
