using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// <see cref="LieutenantDropTestingRule.Flasks"/>: a player's lieutenant felled by an enemy player leaves 0 to 3 flasks, each number as
/// likely, as S2C event 41 to every populated seat.
/// </summary>
public sealed partial class ArenaMatch
{
    private static LieutenantDropTestingRule _lieutenantDropRule = LieutenantDropTestingRule.Off;

    /// <summary>What a player's lieutenant leaves (testing.lieutenantDrop, set once at start).</summary>
    public static LieutenantDropTestingRule LieutenantDropRule => _lieutenantDropRule;

    /// <summary>The rule of every match created afterwards; a value outside the enum is refused and the rule stays.</summary>
    public static void UseLieutenantDropRule(LieutenantDropTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.lieutenantDrop must be off or flasks; the configuration gives {rule:D}.");
        _lieutenantDropRule = rule;
    }

    /// <summary>The time between two rolls for the same lieutenant: the return time of a field captain.</summary>
    public static readonly TimeSpan LieutenantDropPause = TimeSpan.FromSeconds(40);

    /// <summary>The most flasks one lieutenant leaves.</summary>
    public const int LieutenantFlasksAtMost = 3;

    /// <summary>The distance between two flasks of one fall.</summary>
    private const int LieutenantFlaskGap = 40;

    private const int LieutenantDropLines = 50;

    /// <summary>The start line of testing.lieutenantDrop.</summary>
    public static string LieutenantDropStartLine(LieutenantDropTestingRule rule, LieutenantTestingRule lieutenants) =>
        $"Lieutenant's drop: {rule} (" + (rule == LieutenantDropTestingRule.Flasks
            ? $"a player's lieutenant felled by an enemy player leaves 0 to {LieutenantFlasksAtMost} flasks at its body, one roll of {LieutenantFlasksAtMost + 1}, " +
              $"at most one roll in {LieutenantDropPause.TotalSeconds:0} s for each lieutenant; none when an NPC or a lieutenant fells it or its master leaves" +
              (lieutenants == LieutenantTestingRule.Fight ? "" : "; no effect: the lieutenants do not fight")
            : "nothing") + ").";

    /// <summary>The flasks that wait for a body and the last roll of each lieutenant, by its master.</summary>
    private sealed class LieutenantFlasks
    {
        public readonly DateTimeOffset?[] RolledAt = new DateTimeOffset?[ArenaBattleCodec.RoleCount];
        public readonly int[] Waiting = new int[ArenaBattleCodec.RoleCount];
        public readonly DateTimeOffset[] FellAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
        public readonly (int X, int Z)[] FellPlace = new (int X, int Z)[ArenaBattleCodec.RoleCount];
        public readonly bool[] BodyGone = new bool[ArenaBattleCodec.RoleCount];
        public int Lines;
    }

    /// <summary>Null under off: no roll, no packet, no line.</summary>
    private readonly LieutenantFlasks? _ltFlasks = _lieutenantDropRule == LieutenantDropTestingRule.Flasks ? new LieutenantFlasks() : null;

    /// <summary>
    /// Where the body of a lieutenant lies: the place its master's client last reported, else <paramref name="unknown"/>.
    /// </summary>
    private (int X, int Z) LieutenantBodyAt(int master, (int X, int Z) unknown) =>
        _npcPlaced[LieutenantIdOf(master)] ? _npcPlaces[LieutenantIdOf(master)] : unknown;

    /// <summary>An enemy player felled the lieutenant of <paramref name="master"/>: its roll, unless it had one within the pause.</summary>
    private void LieutenantFelledBy(int player, int master, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_ltFlasks is not { } flasks || Outcome is not null || flasks.RolledAt[master] is { } last && now - last < LieutenantDropPause)
            return;
        flasks.RolledAt[master] = now;
        var count = Roll(LieutenantFlasksAtMost + 1);
        if (flasks.Lines++ < LieutenantDropLines)
            LieutenantLog($"Arena match {Id}: lieutenant drop: p{master}'s lieutenant felled by p{player}, {count} flask(s).");
        if (count <= 0)
            return;
        flasks.Waiting[master] = count;
        flasks.FellAt[master] = now;
        flasks.FellPlace[master] = LieutenantBodyAt(master, (_positions[master].X * 50, _positions[master].Z * 50));
        flasks.BodyGone[master] = false;
        if (_dropTiming != DropTimingTestingRule.Corpse)
            ReleaseLieutenantFlasks(flasks, master, now, outbound);
    }

    /// <summary>C2S 17 of a lieutenant's role: only the client that owns it (its master's) knows its body.</summary>
    private void LieutenantBodyGone(int participant, ushort id)
    {
        if (_ltFlasks is { } flasks && MasterOfId(id) is >= 0 and < ArenaBattleCodec.RoleCount and var master &&
            _npcOwner[id] == participant)
            flasks.BodyGone[master] = true;
    }

    /// <summary>With a report and on every tick: the flasks whose body is gone or whose wait is over.</summary>
    private void ReleaseLieutenantFlasks(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_ltFlasks is not { } flasks)
            return;
        for (var master = 0; master < ArenaBattleCodec.RoleCount; master++)
        {
            if (flasks.Waiting[master] == 0)
                continue;
            if (flasks.BodyGone[master] || now - flasks.FellAt[master] >= DropHoldLimit)
                ReleaseLieutenantFlasks(flasks, master, now, outbound);
        }
    }

    private void ReleaseLieutenantFlasks(LieutenantFlasks flasks, int master, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var count = flasks.Waiting[master];
        flasks.Waiting[master] = 0;
        var (x, z) = LieutenantBodyAt(master, flasks.FellPlace[master]);
        for (var flask = 0; flask < count; flask++)
        {
            var offset = count == 2 ? (flask == 0 ? -LieutenantFlaskGap : LieutenantFlaskGap) : (flask - count / 2) * LieutenantFlaskGap;
            SpawnItem(CampaignBattleRuntime.FlaskKind, x + offset, z, now, outbound);
        }
    }

    /// <summary>The master left the battle: its lieutenant goes with it and what waited is forgotten.</summary>
    private void ForgetLieutenantFlasks(int master)
    {
        if (_ltFlasks is { } flasks)
            flasks.Waiting[master] = 0;
    }

    internal int LieutenantFlasksWaiting(int master) { lock (_gate) return _ltFlasks?.Waiting[master] ?? 0; }
}
