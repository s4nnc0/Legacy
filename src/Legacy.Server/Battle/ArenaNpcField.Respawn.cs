using System.Globalization;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopRespawnTestingRule _troopRespawnRule = TroopRespawnTestingRule.Off;

    /// <summary>
    /// The rule of every field created afterwards and of the Campaign runtime (set once at start); a value outside the enum is refused.
    /// </summary>
    public static void UseRespawnRule(TroopRespawnTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopRespawn must be off, timer or blocks.");
        _troopRespawnRule = rule;
    }

    public static TroopRespawnTestingRule RespawnRule => _troopRespawnRule;

    /// <summary>A defeated field formation comes back this long after its captain fell.</summary>
    public static readonly TimeSpan RespawnTimer = TimeSpan.FromSeconds(40);

    /// <summary>Authored units from a formation's home within which a living player holds it under blocks: the garrison's pin.</summary>
    public const int RespawnHoldRadius = NearHoldRadius;

    /// <summary>The <c>troop respawn held:</c> lines of one field.</summary>
    public const int RespawnLineLimit = 150;

    private readonly TroopRespawnTestingRule _troopRespawn = _troopRespawnRule;
    private readonly bool[] _respawnHeld = new bool[ObjectLimit];
    private readonly DateTimeOffset[] _respawnHeldAt = new DateTimeOffset[ObjectLimit];
    private int _respawnHoldLines;
    private DateTimeOffset _respawnPlacesAt = DateTimeOffset.MinValue;
    private IReadOnlyList<(int X, int Z)> _respawnPlacesNow = [];

    /// <summary>
    /// The places (authored units) of the players who hold a cleared formation's home under blocks: in the battle, standing (not fallen),
    /// their client reported a place.
    /// </summary>
    public Func<IReadOnlyList<(int X, int Z)>>? RespawnPlaces { get; set; }

    /// <summary>The rule this field runs with (the rule at its creation).</summary>
    public TroopRespawnTestingRule FieldRespawnRule => _troopRespawn;

    private bool RespawnTimed => _troopRespawn != TroopRespawnTestingRule.Off;

    /// <summary>How long a defeated field formation waits after its captain fell under <paramref name="rule"/>.</summary>
    public static TimeSpan FieldReturnDelayOf(TroopRespawnTestingRule rule) =>
        rule == TroopRespawnTestingRule.Off ? FieldTroopReturn : RespawnTimer;

    /// <summary>How long a defeated field formation of this field waits after its captain fell (before the holds).</summary>
    public TimeSpan FieldReturnDelay => FieldReturnDelayOf(_troopRespawn);

    /// <summary>
    /// The time a defeated soldier formation of this field (its captain down, one that comes back) may come back at the earliest, or null
    /// when it is not waiting for its return.
    /// </summary>
    public DateTimeOffset? ReturnDueOf(ushort objectId) =>
        _groups.FirstOrDefault(item => item.Source.ObjectId == objectId) is { LeaderDown: true, CaptainDownAt: not null } group && Returns(group)
            ? group.ReturnAt
            : null;

    /// <summary>
    /// Under blocks: whether a field formation whose time came is kept away now by a living player with a reported place within
    /// <see cref="RespawnHoldRadius"/> of its home.
    /// </summary>
    public bool IsRespawnHeld(ushort objectId, DateTimeOffset now) =>
        _troopRespawn == TroopRespawnTestingRule.Blocks &&
        _groups.FirstOrDefault(item => item.Source.ObjectId == objectId) is { LeaderDown: true, CaptainDownAt: not null } group &&
        Returns(group) && group.Source.Base < 0 && now >= group.ReturnAt && HomeHeld(group, now, []).Held;

    /// <summary>The time of a field formation whose captain fell now under timer / blocks; a base's squad keeps its time.</summary>
    private DateTimeOffset FieldReturnAt(Group group, DateTimeOffset now) => group.Source.Base < 0 ? now + RespawnTimer : group.ReturnAt;

    /// <summary>The return step's hold under blocks, after the survivors' holds.</summary>
    private bool HoldsPresence(Group group, IReadOnlyList<(int X, int Z)> players, DateTimeOffset now)
    {
        if (_troopRespawn != TroopRespawnTestingRule.Blocks || group.Source.Base >= 0)
            return false;
        var (held, nearest, within) = HomeHeld(group, now, players);
        var slot = group.Source.ObjectId < _respawnHeld.Length ? group.Source.ObjectId : 0;
        if (held)
        {
            if (!_respawnHeld[slot])
            {
                _respawnHeld[slot] = true;
                _respawnHeldAt[slot] = now;
                RespawnLine(group, held: true, nearest, within, TimeSpan.Zero);
            }
            return true;
        }
        if (_respawnHeld[slot])
        {
            _respawnHeld[slot] = false;
            RespawnLine(group, held: false, nearest, within, now - _respawnHeldAt[slot]);
        }
        return false;
    }

    /// <summary>The holders' places of the step (one read of <see cref="RespawnPlaces"/> a step), else the step's players.</summary>
    private IReadOnlyList<(int X, int Z)> RespawnPlacesOf(DateTimeOffset now, IReadOnlyList<(int X, int Z)> players)
    {
        if (RespawnPlaces is not { } source)
            return players;
        if (now != _respawnPlacesAt)
        {
            _respawnPlacesNow = source();
            _respawnPlacesAt = now;
        }
        return _respawnPlacesNow;
    }

    /// <summary>
    /// Whether a holder stands within the radius of the formation's home, the nearest holder's distance (−1: none) and how many are within.
    /// </summary>
    private (bool Held, int Nearest, int Within) HomeHeld(Group group, DateTimeOffset now, IReadOnlyList<(int X, int Z)> players)
    {
        var best = -1L;
        var within = 0;
        const long reach = (long)RespawnHoldRadius * RespawnHoldRadius;
        foreach (var (x, z) in RespawnPlacesOf(now, players))
        {
            var dx = (long)x - group.Source.X;
            var dz = (long)z - group.Source.Z;
            var square = dx * dx + dz * dz;
            if (best < 0 || square < best)
                best = square;
            if (square <= reach)
                within++;
        }
        return (within > 0, best < 0 ? -1 : (int)Math.Round(Math.Sqrt(best)), within);
    }

    /// <summary>One <c>troop respawn held:</c> line, at most <see cref="RespawnLineLimit"/> a field.</summary>
    private void RespawnLine(Group group, bool held, int nearest, int within, TimeSpan heldFor)
    {
        if (_respawnHoldLines >= RespawnLineLimit || Log is not { } log)
            return;
        _respawnHoldLines++;
        var place = nearest < 0
            ? "no living player with a reported place"
            : $"the nearest living player {nearest.ToString(CultureInfo.InvariantCulture)} from its home";
        log($"troop respawn held: object {group.Source.ObjectId} proto {group.Source.Prototype} team {group.Source.Team}, " + (held
            ? $"held (blocks): {place}, {within} within {RespawnHoldRadius}"
            : $"let go (blocks): {place}, nobody within {RespawnHoldRadius}, held {heldFor.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s"));
    }

    /// <summary>Whether the Campaign runtime takes the field's rule for its formations: troopRespawn timer or blocks.</summary>
    internal static bool CampaignRespawnTimed => _troopRespawnRule != TroopRespawnTestingRule.Off;

    /// <summary>
    /// The Campaign runtime's time for a soldier group whose last member fell now under timer / blocks (a field formation or the squad of a
    /// troops base; the runtime brings back only those).
    /// </summary>
    internal static TimeSpan? CampaignReturnAt(CampaignUnitRole role, TimeSpan? captainDownAt, TimeSpan now) =>
        _troopRespawnRule != TroopRespawnTestingRule.Off && role == CampaignUnitRole.Soldier
            ? LaterOf((captainDownAt ?? now) + RespawnTimer, now + SurvivorGrace)
            : null;

    private static TimeSpan LaterOf(TimeSpan first, TimeSpan second) => first >= second ? first : second;

    /// <summary>Under timer / blocks.</summary>
    internal static bool CampaignLeaderlessDue(bool returns, CampaignUnitRole role, TimeSpan captainDownAt, TimeSpan now) =>
        _troopRespawnRule != TroopRespawnTestingRule.Off && returns && role == CampaignUnitRole.Soldier &&
        now >= captainDownAt + RespawnTimer;

    /// <summary>The holds of a due Campaign formation whose members stand, the field's under survivorHold near.</summary>
    internal static bool CampaignSurvivorsHold(TimeSpan now, TimeSpan lastFight, bool[] alive, byte[] roles, bool[] placed, int[] roleX,
        int[] roleZ, int playerX, int playerZ)
    {
        if (now - lastFight < CampaignBattleRuntime.EngagementHold)
            return true;
        for (var member = 0; member < roles.Length && member < alive.Length; member++)
        {
            var role = roles[member];
            if (!alive[member] || role == 0 || role >= placed.Length)
                continue;
            if (!placed[role])
                return true;
            var dx = (long)(roleX[role] / 50) - playerX;
            var dz = (long)(roleZ[role] / 50) - playerZ;
            if ((int)Math.Sqrt(dx * dx + dz * dz) <= NearHoldRadius)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Event 15 of a formation the Campaign runtime brought back, sent before its event 29 (a troops base's squad: event 8 with the full
    /// reserve first, as the field sends it).
    /// </summary>
    internal static byte[] CampaignRearm(int sequence, ushort objectId, int squadBase)
    {
        var events = new ArenaBattleCodec.Events();
        if (squadBase is >= 0 and < Game.CampaignMeleeLayouts.MaximumBases)
            ArenaBattleCodec.TroopReserve(events, (byte)squadBase, ArenaBattleCodec.TroopBaseReserve);
        return ArenaBattleCodec.Rearm(events, objectId).Build(sequence);
    }

    /// <summary>
    /// The Campaign runtime's hold under blocks: its player (who does not fall there) stands within <see cref="RespawnHoldRadius"/> of a
    /// field formation's home and its client reported its place.
    /// </summary>
    internal static bool CampaignHolds(int squadBase, int homeX, int homeZ, int playerX, int playerZ, bool reported)
    {
        if (_troopRespawnRule != TroopRespawnTestingRule.Blocks || squadBase >= 0 || !reported)
            return false;
        var dx = (long)playerX - homeX;
        var dz = (long)playerZ - homeZ;
        return dx * dx + dz * dz <= (long)RespawnHoldRadius * RespawnHoldRadius;
    }

    /// <summary>The start line of the rule.</summary>
    public static string RespawnStartLine(TroopRespawnTestingRule rule) =>
        $"Troop respawn: {rule} (" + (rule == TroopRespawnTestingRule.Off
            ? $"a field formation comes back {FieldTroopReturn.TotalSeconds:0} s after its captain fell, a Campaign formation " +
              $"{CampaignBattleRuntime.TroopReturn.TotalSeconds:0} s after its last member"
            : $"a field soldier formation comes back {RespawnTimer.TotalSeconds:0} s after its captain fell in every battle mode (Mock, Melee " +
              "and Quick Melee Confront, Arena, Campaign), with the holds of its survivors" +
              (rule == TroopRespawnTestingRule.Blocks
                  ? $", and not while a living player with a reported place stands within {RespawnHoldRadius} of its home: it comes back in " +
                    "the first step nobody does"
                  : "") +
              $"; survivorHold near holds in the Arena too; a Campaign formation waits for a member within {NearHoldRadius} of its player or at " +
              $"a place no client reported and {CampaignBattleRuntime.EngagementHold.TotalSeconds:0} s after its last fight, the farther ones leave " +
              "with the return, and event 15 comes before the event 29 of every formation the Campaign brings back" +
              $"; troops-base squads keep {BaseTroopReturn.TotalSeconds:0} s on the field, the squads of a Campaign troops base come back " +
              $"{RespawnTimer.TotalSeconds:0} s after their captain as its formations do" +
              (rule == TroopRespawnTestingRule.Blocks ? ", without the hold of blocks" : "") +
              (rule == TroopRespawnTestingRule.Blocks
                  ? $"; a troop respawn held: line when a hold starts and when it ends, at most {RespawnLineLimit} a match"
                  : "")) + ").";

    /// <summary>
    /// The edit of the troop return rule's start line (<see cref="ReturnStartLine"/>) under timer / blocks, whose timer phrase names the 15
    /// s of a field formation; null under off.
    /// </summary>
    public static Func<string, string>? ReturnLineEdit(TroopRespawnTestingRule rule)
    {
        if (rule == TroopRespawnTestingRule.Off)
            return null;
        var before = $"{FieldTroopReturn.TotalSeconds:0} s / {BaseTroopReturn.TotalSeconds:0} s timers unchanged";
        var after = $"{BaseTroopReturn.TotalSeconds:0} s timer of a troops-base squad unchanged, a field formation's " +
            $"{RespawnTimer.TotalSeconds:0} s after its captain" + (rule == TroopRespawnTestingRule.Blocks
                ? $" and its hold while a living player stands within {RespawnHoldRadius} of its home"
                : "") + " (troopRespawn)";
        return line => line.Replace(before, after, StringComparison.Ordinal);
    }

    public static Func<string, string>? HoldLineEdit(TroopRespawnTestingRule rule) =>
        rule == TroopRespawnTestingRule.Off
            ? null
            : line => line.Replace("; every mode but Arena;", "; every mode, the Arena too (troopRespawn);", StringComparison.Ordinal);
}
