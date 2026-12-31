using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The Musou a player earns.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The detail of the hit report being judged (null for a report without it).</summary>
    private ClientHitDetail? _reportedHit;
    private int _musouTrace;
    private readonly bool[] _chargeSeen = new bool[ArenaBattleCodec.RoleCount];
    private int _chargeTrace;

    private bool GainMusouForHit(int attacker, BattleMusouGauge gauge)
    {
        // A vorpal hit costs Musou instead (ArenaMatch.Vorpal.cs).
        if (_vorpal is not null)
            return false;
        // The Elemental Guard's counter is paid for in Musou (C2S 4); it earns none.
        if (_reportedHit is { } counter && (counter.Flags & GuardCounterHitFlag) != 0 && _guardOn[attacker])
            return false;
        var power = _reportedHit is { } hit ? BattleMusouPower.Of(gauge.ActionSet, hit) : -1;
        if (SpiritMovesOn && _reportedHit is { } spiritHit && SpiritSetOf(attacker) is >= 0 and var spiritSet)
            power = BattleMusouPower.Of(spiritSet, spiritHit);
        var gained = GainForHitUnderRule(attacker, gauge, power, out var gain);
        NoteMusouHit(attacker, _reportedHit?.Motion, gained ? gain : 0, gauge);
        if (_musouTrace++ < 80)
            ConsoleLog.Info($"Arena match {Id}: p{attacker} Musou for a hit (motion {_reportedHit?.Motion.ToString() ?? "-"}, attack " +
                $"{(_reportedHit is { AttackId: < ClientHitDetail.NoAttack } withAttack ? withAttack.AttackId.ToString() : "none")}, " +
                $"power {(power < 0 ? "unknown, flat" : power.ToString())}): {(gained ? "+" + gain : "no change")}, " +
                $"{gauge.Value}/{gauge.Maximum}.");
        return gained;
    }

    /// <summary>The charge of every living player that holds L: event 38 as the gauge rises.</summary>
    private void ChargeMusou(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        _chargedAt = now;
        foreach (var seat in PopulatedSeats(-1))
        {
            var p = seat.Participant;
            if (seat.Musou is not { } gauge)
                continue;
            if (_down[p] || !seat.Connected)
                gauge.StopCharge();
            else if (ChargedMusou(p, gauge, now))
                Queue(outbound, p, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
            if (gauge.Charging != _chargeSeen[p] && _chargeTrace++ < 120)
                ConsoleLog.Info($"Arena match {Id}: p{p} Musou charge {(gauge.Charging ? "start" : "stop")}: {gauge.Value}/{gauge.Maximum}.");
            _chargeSeen[p] = gauge.Charging;
        }
    }
}
