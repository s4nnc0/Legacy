using System.Globalization;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The radius, in authored units, of the troops counted around a struck player.</summary>
    public const int NpcTraceRadius = 100;

    private const int TraceSoldier = 0, TraceLeader = 1, TraceNamed = 2, TraceUnknown = 3;
    private const int TraceFallFillIn = 4, TraceFallPlayer = 5, TraceFallOther = 6;
    private static readonly string[] TraceFallNames = ["soldier", "leader", "named", "unknown NPC", "fill-in", "player", "other"];

    private static NpcHitTraceTestingRule _npcHitTraceRule = NpcHitTraceTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start; the runtime check of both roles reads it).</summary>
    public static NpcHitTraceTestingRule NpcHitTraceRule => _npcHitTraceRule;

    /// <summary>Refuses, as the start does, a value outside the enum; the rule then stays.</summary>
    public static void UseNpcHitTraceRule(NpcHitTraceTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.npcHitTrace must be off or on.");
        _npcHitTraceRule = rule;
    }

    /// <summary>The rule's start line.</summary>
    public static string NpcHitTraceStartLine(NpcHitTraceTestingRule rule) => $"NPC hit trace: {rule} (" +
        (rule == NpcHitTraceTestingRule.On
            ? "per battle, one line at its end: the NPC hits on players by soldier, leader and named attacker, per player and per " +
              $"second, in the guard stance, the troops of each side within {NpcTraceRadius} of the struck player, the formations " +
              "of more than one owner, the fill-in hits, the players' falls by cause and the AI seeds"
            : "nothing is counted") + ").";

    private readonly NpcHitTraceTestingRule _npcHitTrace = _npcHitTraceRule;

    private bool NpcHitTraceOn => _npcHitTrace == NpcHitTraceTestingRule.On;

    private readonly int[] _traceNpcHits = new int[4];
    private readonly int[] _traceNpcHitsOn = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _traceFillInHitsOn = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _traceFalls = new int[7];
    private readonly sbyte[] _traceFallCause = new sbyte[ArenaBattleCodec.RoleCount];
    private int _traceGuardHits;
    private long _traceEnemyNear, _traceOwnNear, _traceNeutralNear;
    private int _traceSplitHits, _traceMostOwners;
    private string? _npcHitTraceLine;

    /// <summary>The kind of a live NPC role: a soldier, a leader without a name tag, a named leader, or unknown (no formation).</summary>
    private int NpcTraceKind(ushort role)
    {
        if (_npcs.SourceOfRole(role) is not { } source)
            return TraceUnknown;
        if (!_npcs.IsClientLeader(role))
            return TraceSoldier;
        return IsNamed(new ArenaNpcField.NpcFall(source, true, false)) ? TraceNamed : TraceLeader;
    }

    /// <summary>An NPC's hit that took Life from <paramref name="target"/> (its own client's report).</summary>
    private void TraceNpcHit(int target, ushort role, bool fell)
    {
        var kind = NpcTraceKind(role);
        _traceNpcHits[kind]++;
        _traceNpcHitsOn[target]++;
        if (IsGuardStance(_ownMotion[target]))
            _traceGuardHits++;
        var team = Find(target) is { } struck ? struck.Team : -1;
        var (first, second, neutral) = NpcsNear(_positions[target]);
        _traceOwnNear += team == 0 ? first : team == 1 ? second : 0;
        _traceEnemyNear += team == 0 ? second : team == 1 ? first : 0;
        _traceNeutralNear += neutral;
        var owners = OwnersOfFormation(role);
        if (owners > 1)
            _traceSplitHits++;
        _traceMostOwners = Math.Max(_traceMostOwners, owners);
        _traceFallCause[target] = fell ? (sbyte)(1 + kind) : (sbyte)0;
    }

    /// <summary>A fill-in's hit that took Life from <paramref name="target"/>.</summary>
    private void TraceFillInHit(int target, bool fell)
    {
        _traceFillInHitsOn[target]++;
        _traceFallCause[target] = fell ? (sbyte)(1 + TraceFallFillIn) : (sbyte)0;
    }

    /// <summary>A fall (<see cref="PlayerDown"/>): a player's, by the hit that felled it, else by a player, else other.</summary>
    private void TraceFall(int target, int? attacker)
    {
        var cause = _traceFallCause[target];
        _traceFallCause[target] = 0;
        if (_fillIns is { } state && state.IsSeat[target])
            return;
        _traceFalls[cause > 0 ? cause - 1 : attacker is >= 0 ? TraceFallPlayer : TraceFallOther]++;
    }

    /// <summary>The live NPCs within <see cref="NpcTraceRadius"/> of a place, by team (0, 1, neutral).</summary>
    private (int First, int Second, int Neutral) NpcsNear((int X, int Z) at)
    {
        var counts = new int[3];
        for (int role = CampaignNpcPlanner.FirstNpcRole; role < _npcPlaced.Length; role++)
        {
            if (_npcs.SourceOfRole((ushort)role) is not { } source)
                continue;
            var (x, z) = _npcPlaced[role] ? (_npcPlaces[role].X / 50, _npcPlaces[role].Z / 50) : (source.X, source.Z);
            var dx = (long)x - at.X;
            var dz = (long)z - at.Z;
            if (dx * dx + dz * dz <= (long)NpcTraceRadius * NpcTraceRadius)
                counts[Math.Min((int)source.Team, 2)]++;
        }
        return (counts[0], counts[1], counts[2]);
    }

    /// <summary>How many clients own the live roles of the formation of <paramref name="role"/> now.</summary>
    private int OwnersOfFormation(ushort role)
    {
        Span<bool> seen = stackalloc bool[ArenaBattleCodec.RoleCount];
        var owners = 0;
        foreach (var member in _npcs.RolesOfGroupOf(role))
        {
            if (member == 0 || _npcOwner[member] is not (>= 0 and < ArenaBattleCodec.RoleCount) || seen[_npcOwner[member]])
                continue;
            seen[_npcOwner[member]] = true;
            owners++;
        }
        return owners;
    }

    /// <summary>At the end, under the match lock: the line, kept for <see cref="WriteNpcHitTrace"/>.</summary>
    private void PrepareNpcHitTrace()
    {
        var elapsed = _startedAt is { } started ? (_clock() - started).TotalSeconds : 0;
        var hits = _traceNpcHits.Sum();
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Arena match {Id}: NPC hit trace: {hits} NPC hit(s) on players in {elapsed:0} s (")
            .Append(elapsed > 0 ? (hits / elapsed).ToString("0.00", CultureInfo.InvariantCulture) : "0.00")
            .Append(CultureInfo.InvariantCulture, $"/s): soldier {_traceNpcHits[TraceSoldier]}, leader {_traceNpcHits[TraceLeader]}, ")
            .Append(CultureInfo.InvariantCulture, $"named {_traceNpcHits[TraceNamed]}, unknown {_traceNpcHits[TraceUnknown]}; by player ")
            .Append(PerPlayer(_traceNpcHitsOn))
            .Append(CultureInfo.InvariantCulture, $"; {_traceGuardHits} in the guard stance; troops within {NpcTraceRadius} per hit: enemy ")
            .Append(PerHit(_traceEnemyNear, hits)).Append(", own ").Append(PerHit(_traceOwnNear, hits))
            .Append(", neutral ").Append(PerHit(_traceNeutralNear, hits))
            .Append(CultureInfo.InvariantCulture, $"; {_traceSplitHits} from a formation of 2 or more owners (most {_traceMostOwners}); ")
            .Append(CultureInfo.InvariantCulture, $"{_traceFillInHitsOn.Sum()} fill-in hit(s) on players (")
            .Append(PerPlayer(_traceFillInHitsOn)).Append("); player falls: ")
            .Append(string.Join(", ", TraceFallNames.Select((name, index) => $"{name} {_traceFalls[index]}")))
            .Append("; AI seeds ").Append(BattleAiSeeds.Describe()).Append('.');
        _npcHitTraceLine = text.ToString();
    }

    /// <summary>After the match lock: the end's line, once.</summary>
    private void WriteNpcHitTrace()
    {
        if (Interlocked.Exchange(ref _npcHitTraceLine, null) is { } line)
            ConsoleLog.Info(line);
    }

    private static string PerPlayer(int[] counts)
    {
        var parts = counts.Select((count, participant) => (count, participant)).Where(item => item.count > 0)
            .Select(item => $"p{item.participant} {item.count}").ToArray();
        return parts.Length == 0 ? "none" : string.Join(", ", parts);
    }

    private static string PerHit(long total, int hits) =>
        (hits == 0 ? 0 : (double)total / hits).ToString("0.0", CultureInfo.InvariantCulture);
}
