namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private const int LedgerMotions = 256;
    private const int LedgerTopMotions = 8;

    private readonly int[] _ledgerHits = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerZeroHits = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerHitGain = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerMotionHits = new int[ArenaBattleCodec.RoleCount * LedgerMotions];
    private readonly int[] _ledgerMotionGain = new int[ArenaBattleCodec.RoleCount * LedgerMotions];
    private readonly int[] _ledgerTaken = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerTakenGain = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerOwnDrains = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerOwnDrained = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerStruckDrains = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerStruckDrained = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerCharge = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerPeak = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _ledgerMaximum = new int[ArenaBattleCodec.RoleCount];

    /// <summary>A hit the player dealt was judged for Musou: its motion and what it earned (0 for nothing).</summary>
    private void NoteMusouHit(int attacker, byte? motion, int gain, BattleMusouGauge gauge)
    {
        if (attacker is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        if (gain > 0)
        {
            _ledgerHits[attacker]++;
            _ledgerHitGain[attacker] += gain;
        }
        else
            _ledgerZeroHits[attacker]++;
        if (motion is { } row)
        {
            _ledgerMotionHits[attacker * LedgerMotions + row]++;
            _ledgerMotionGain[attacker * LedgerMotions + row] += Math.Max(0, gain);
        }
        NotePeak(attacker, gauge);
    }

    /// <summary>A hit the player took earned it Musou.</summary>
    private void NoteMusouTaken(int victim, int gain, BattleMusouGauge gauge)
    {
        if (victim is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        _ledgerTaken[victim]++;
        _ledgerTakenGain[victim] += gain;
        NotePeak(victim, gauge);
    }

    /// <summary>A vorpal verdict drained the player's gauge: on its own charge attack, or as the one struck.</summary>
    private void NoteMusouDrained(int participant, int? before, int? after, bool own)
    {
        if (participant is < 0 or >= ArenaBattleCodec.RoleCount || before is not { } from || after is not { } to || to >= from)
            return;
        if (own)
        {
            _ledgerOwnDrains[participant]++;
            _ledgerOwnDrained[participant] += from - to;
        }
        else
        {
            _ledgerStruckDrains[participant]++;
            _ledgerStruckDrained[participant] += from - to;
        }
    }

    /// <summary>The charge stance raised the gauge; true when it did (event 38 follows).</summary>
    private bool ChargedMusou(int participant, BattleMusouGauge gauge, DateTimeOffset now)
    {
        if (_witherLock == Configuration.WitherLockTestingRule.Everyone) { if (HeldByWither(participant, gauge, now)) return false; } else
        if (WitherLocks(participant))
            return false;
        var before = gauge.Value;
        if (!gauge.ChargeTickAt(now, ChargeRateOf(participant, gauge)))
            return false;
        _ledgerCharge[participant] += Math.Max(0, gauge.Value - before);
        NotePeak(participant, gauge);
        return true;
    }

    private void NotePeak(int participant, BattleMusouGauge gauge)
    {
        _ledgerPeak[participant] = Math.Max(_ledgerPeak[participant], gauge.Value);
        _ledgerMaximum[participant] = gauge.Maximum;
    }

    /// <summary>One line a player at the end of the battle (queued; written after the match lock).</summary>
    private void LogMusouLedger()
    {
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_ledgerHits[p] + _ledgerZeroHits[p] + _ledgerTaken[p] + _ledgerOwnDrains[p] + _ledgerStruckDrains[p] + _ledgerCharge[p] == 0)
                continue;
            var motions = Enumerable.Range(0, LedgerMotions).Where(row => _ledgerMotionHits[p * LedgerMotions + row] > 0)
                .OrderByDescending(row => _ledgerMotionHits[p * LedgerMotions + row]).Take(LedgerTopMotions)
                .Select(row => $"{row} x{_ledgerMotionHits[p * LedgerMotions + row]} +{_ledgerMotionGain[p * LedgerMotions + row]}");
            AuthorityLine($"Musou ledger p{p} ({participant.Name}): peak {_ledgerPeak[p]}/{_ledgerMaximum[p]}; hits +{_ledgerHitGain[p]} " +
                $"from {_ledgerHits[p]} (and {_ledgerZeroHits[p]} that earned nothing); by motion [{string.Join(", ", motions)}]; " +
                $"taken +{_ledgerTakenGain[p]} from {_ledgerTaken[p]}; vorpal -{_ledgerOwnDrained[p]} in {_ledgerOwnDrains[p]} own charge " +
                $"attack(s), -{_ledgerStruckDrained[p]} in {_ledgerStruckDrains[p]} as the one struck; charge +{_ledgerCharge[p]}.");
        }
    }
}
