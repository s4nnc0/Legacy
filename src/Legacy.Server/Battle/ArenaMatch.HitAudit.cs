using System.Globalization;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>How far apart in time the attacker's and the target's report of one hit on a player may be to make a pair.</summary>
    public static readonly TimeSpan HitAuditPairWindow = TimeSpan.FromSeconds(1);

    /// <summary>The reports of one side of one attacker-target pair waiting for the other side's (older ones go unpaired).</summary>
    public const int HitAuditPending = 16;

    internal const int AuditNpcOwn = 0, AuditNpcForeign = 1, AuditNpcOwnReport = 2, AuditNpcThird = 3, AuditNpcFallen = 4,
        AuditNpcNoTroop = 5, AuditNpcSameSide = 6, AuditByAttacker = 7, AuditByTarget = 8, AuditPaired = 9, AuditAttackerAlone = 10,
        AuditTargetAlone = 11, AuditAccepted = 12, AuditNeither = 13, AuditNoParticipant = 14, AuditSameTeam = 15, AuditFallen = 16,
        AuditRevived = 17, AuditTargetJudges = 18, AuditOther = 19, AuditCounters = 20;

    /// <summary>The refusals of <see cref="PlayerHitsPlayer"/> in the order of its checks, with their counters.</summary>
    private static readonly (string Refusal, int Counter)[] AuditRefusals =
    [
        ("neither actor is the reporter's", AuditNeither),
        ("no such participant", AuditNoParticipant),
        ("same team", AuditSameTeam),
        ("a fallen player", AuditFallen),
        ("just revived", AuditRevived),
        ("the target's own client reports the hits it takes", AuditTargetJudges),
    ];

    private static HitAuditTestingRule _hitAuditRule = HitAuditTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start; the runtime check of both roles reads it).</summary>
    public static HitAuditTestingRule HitAuditRule => _hitAuditRule;

    /// <summary>Refuses, as the start does, a value outside the enum; the rule then stays.</summary>
    public static void UseHitAuditRule(HitAuditTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.hitAudit must be off or summary.");
        _hitAuditRule = rule;
    }

    /// <summary>The rule's start line.</summary>
    public static string HitAuditStartLine(HitAuditTestingRule rule) => $"Hit audit: {rule} (" +
        (rule == HitAuditTestingRule.Summary
            ? "per battle, one line per seat at its end: the hit reports on NPCs accepted from the attacker's own client and from " +
              "the NPC's owner, the refused ones by reason; the hit reports on players from the attacker and from the target, " +
              $"paired within {HitAuditPairWindow.TotalSeconds:0} s, the accepted and refused ones by reason; no distance"
            : "nothing is counted") + ").";

    /// <summary>The counters of one battle; null unless the battle was created under summary.</summary>
    private sealed class HitAuditCounts
    {
        public readonly long[] Seat = new long[ArenaBattleCodec.RoleCount * AuditCounters];

        /// <summary>
        /// Per attacker-target pair (attacker × 8 + target) and side (0 the attacker's, 1 the target's) the waiting reports.
        /// </summary>
        public readonly long[] PendingAt = new long[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount * 2 * HitAuditPending];
        public readonly int[] PendingFirst = new int[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount * 2];
        public readonly int[] PendingCount = new int[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount * 2];
    }

    private readonly HitAuditCounts? _hitAuditCounts = _hitAuditRule == HitAuditTestingRule.Summary ? new HitAuditCounts() : null;
    private string[]? _hitAuditLines;

    private bool HitAuditOn => _hitAuditCounts is not null;

    /// <summary>A hit report on an NPC, before <see cref="PlayerHitsNpc"/>'s refusal: the same checks in the same order.</summary>
    private void NoteNpcHitAudit(int reporter, int attacker, int decider, int team)
    {
        if (_hitAuditCounts is not { } counts || attacker is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var counter = reporter != decider ? (reporter == attacker ? AuditNpcOwnReport : AuditNpcThird)
            : Find(attacker) is not { } striker || _down[attacker] ? AuditNpcFallen
            : team < 0 ? AuditNpcNoTroop
            : team == striker.Team ? AuditNpcSameSide
            : decider == attacker ? AuditNpcOwn : AuditNpcForeign;
        counts.Seat[attacker * AuditCounters + counter]++;
    }

    private void NotePvpHitAudit(int reporter, int attacker, int target, string refusal, DateTimeOffset now)
    {
        if (_hitAuditCounts is not { } counts || attacker is < 0 or >= ArenaBattleCodec.RoleCount ||
            target is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var seat = attacker * AuditCounters;
        var outcome = AuditAccepted;
        if (refusal.Length != 0)
        {
            outcome = AuditOther;
            foreach (var (text, counter) in AuditRefusals)
                if (string.Equals(text, refusal, StringComparison.Ordinal))
                {
                    outcome = counter;
                    break;
                }
        }
        counts.Seat[seat + outcome]++;
        var attackerSide = reporter == attacker;
        if (attackerSide == (reporter == target))
            return;
        counts.Seat[seat + (attackerSide ? AuditByAttacker : AuditByTarget)]++;
        var pair = attacker * ArenaBattleCodec.RoleCount + target;
        var mine = pair * 2 + (attackerSide ? 0 : 1);
        var theirs = pair * 2 + (attackerSide ? 1 : 0);
        var at = now.UtcTicks;
        ExpireHitAudit(counts, mine, at, seat);
        ExpireHitAudit(counts, theirs, at, seat);
        if (counts.PendingCount[theirs] > 0)
        {
            counts.PendingFirst[theirs] = (counts.PendingFirst[theirs] + 1) % HitAuditPending;
            counts.PendingCount[theirs]--;
            counts.Seat[seat + AuditPaired]++;
            return;
        }
        if (counts.PendingCount[mine] == HitAuditPending)
            DropOldestHitAudit(counts, mine, seat);
        counts.PendingAt[mine * HitAuditPending + (counts.PendingFirst[mine] + counts.PendingCount[mine]) % HitAuditPending] = at;
        counts.PendingCount[mine]++;
    }

    /// <summary>The waiting reports of one side older than the pair window: unpaired.</summary>
    private static void ExpireHitAudit(HitAuditCounts counts, int side, long now, int seat)
    {
        while (counts.PendingCount[side] > 0 &&
               now - counts.PendingAt[side * HitAuditPending + counts.PendingFirst[side]] > HitAuditPairWindow.Ticks)
            DropOldestHitAudit(counts, side, seat);
    }

    private static void DropOldestHitAudit(HitAuditCounts counts, int side, int seat)
    {
        counts.PendingFirst[side] = (counts.PendingFirst[side] + 1) % HitAuditPending;
        counts.PendingCount[side]--;
        counts.Seat[seat + (side % 2 == 0 ? AuditAttackerAlone : AuditTargetAlone)]++;
    }

    /// <summary>
    /// At the end, under the match lock: every waiting report goes unpaired, then one line per seat, kept for <see cref="WriteHitAudit"/>.
    /// </summary>
    private void PrepareHitAudit()
    {
        if (_hitAuditCounts is not { } counts)
            return;
        for (var side = 0; side < counts.PendingCount.Length; side++)
            while (counts.PendingCount[side] > 0)
                DropOldestHitAudit(counts, side, side / 2 / ArenaBattleCodec.RoleCount * AuditCounters);
        _hitAuditLines = [.. Participants.OrderBy(item => item.Index).Select(item => HitAuditLine(item.Index, item.CharacterId, counts.Seat))];
    }

    /// <summary>After the match lock: the end's lines, once.</summary>
    private void WriteHitAudit()
    {
        if (Interlocked.Exchange(ref _hitAuditLines, null) is { } lines)
            foreach (var line in lines)
                ConsoleLog.Info(line);
    }

    private string HitAuditLine(int seat, int characterId, long[] counters)
    {
        long C(int counter) => counters[seat * AuditCounters + counter];
        var npcAccepted = C(AuditNpcOwn) + C(AuditNpcForeign);
        var npcRefused = C(AuditNpcOwnReport) + C(AuditNpcThird) + C(AuditNpcFallen) + C(AuditNpcNoTroop) + C(AuditNpcSameSide);
        var refused = C(AuditNeither) + C(AuditNoParticipant) + C(AuditSameTeam) + C(AuditFallen) + C(AuditRevived) +
            C(AuditTargetJudges) + C(AuditOther);
        return new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"Arena match {Id}: hit audit p{seat} (character {characterId}): on NPCs ")
            .Append(CultureInfo.InvariantCulture, $"{npcAccepted} accepted ({C(AuditNpcOwn)} judged by its own client, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditNpcForeign)} by another client), {npcRefused} refused ")
            .Append(CultureInfo.InvariantCulture, $"({C(AuditNpcOwnReport)} its own report of another client's NPC, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditNpcThird)} a third client's report, {C(AuditNpcFallen)} a fallen or absent attacker, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditNpcNoTroop)} no NPC, {C(AuditNpcSameSide)} its own side); on players ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditByAttacker)} report(s) by the attacker, {C(AuditByTarget)} by the target, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditPaired)} pair(s) within {HitAuditPairWindow.TotalSeconds:0} s, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditAttackerAlone)} by the attacker and {C(AuditTargetAlone)} by the target without a pair; ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditAccepted)} accepted, {refused} refused ({C(AuditNeither)} neither actor the reporter's, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditNoParticipant)} no such participant, {C(AuditSameTeam)} same team, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditFallen)} a fallen player, {C(AuditRevived)} just revived, ")
            .Append(CultureInfo.InvariantCulture, $"{C(AuditTargetJudges)} the target's own client judges, {C(AuditOther)} other); ")
            .Append(CultureInfo.InvariantCulture, $"its own client's last packet before the end: {HitAuditLastPacket(seat)}.")
            .ToString();
    }

    private string HitAuditLastPacket(int seat) =>
        _seats[seat] is { } own ? unchecked((uint)own.Sequence).ToString(CultureInfo.InvariantCulture) : "none";
}
