using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The Elemental Guard.</summary>
public sealed partial class ArenaMatch
{
    public const int GuardRequestEvent = 3;
    public const int GuardCounterEvent = 4;
    public const uint GuardFlag = 0x2000;
    public const uint AttackUpFlag = 0x40;
    public const uint DefenseUpFlag = 0x80;
    public const uint SpeedUpFlag = 0x100;
    public const uint SealFlag = 0x200;
    public const uint AdvanceFlag = 0x400;
    public const uint ElementImmunityFlag = 0x20;
    public const byte GuardCounterHitFlag = 0x40;
    public const int GuardCounterCostPercent = 10;
    public static readonly TimeSpan GuardEchoDelay = TimeSpan.FromSeconds(1);

    /// <summary>The echo's wait under <see cref="GuardEchoTestingRule.HalfSecond"/>.</summary>
    public static readonly TimeSpan GuardEchoHalfDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>The faster charge-block activation under testing.guardEcho fast.</summary>
    public static readonly TimeSpan GuardEchoFastDelay = TimeSpan.FromSeconds(0.35);

    /// <summary>The Musou a held guard costs a second under <see cref="GuardDrainTestingRule.TwentyFivePerSecond"/>.</summary>
    public const double GuardDrainPerSecond = 25;

    /// <summary>The Musou a held guard costs a second under <see cref="GuardDrainTestingRule.TenPerSecond"/>.</summary>
    public const double GuardDrainTenPerSecond = 10;

    private static GuardEchoTestingRule _guardEchoRule = GuardEchoTestingRule.OneSecond;

    /// <summary>When the guard's echo goes out after the request (testing.guardEcho, set once at start).</summary>
    public static GuardEchoTestingRule GuardEchoRule => _guardEchoRule;

    /// <summary>The rule of every match started afterwards; a value outside the enum is refused and the rule stays.</summary>
    public static void UseGuardEchoRule(GuardEchoTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.guardEcho must be oneSecond, halfSecond or fast; the configuration gives {rule:D}.");
        _guardEchoRule = rule;
    }

    /// <summary>The start line of testing.guardEcho.</summary>
    public static string GuardEchoStartLine(GuardEchoTestingRule rule) =>
        $"Guard echo: {rule} (the Elemental Guard's echo, event 39 with 0x2000 to every client, " + (rule switch
        {
            GuardEchoTestingRule.Fast => "0.35 s after the request",
            GuardEchoTestingRule.HalfSecond => "0.5 s after the request",
            _ => $"{GuardEchoDelay.TotalSeconds:0} s after the request",
        }) + ").";

    /// <summary>The wait of the echo under a value of testing.guardEcho.</summary>
    public static TimeSpan GuardEchoWaitOf(GuardEchoTestingRule rule) =>
        rule switch
        {
            GuardEchoTestingRule.Fast => GuardEchoFastDelay,
            GuardEchoTestingRule.HalfSecond => GuardEchoHalfDelay,
            _ => GuardEchoDelay,
        };

    /// <summary>The wait of this match's echoes (testing.guardEcho when it was created).</summary>
    private readonly TimeSpan _guardEchoWait = GuardEchoWaitOf(_guardEchoRule);

    /// <summary>The actual activation wait in seconds, including the faster rule.</summary>
    private string GuardEchoWaitText => _guardEchoWait.TotalSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static GuardDrainTestingRule _guardDrainRule = GuardDrainTestingRule.Off;

    /// <summary>Whether a held guard costs Musou (testing.guardDrain, set once at start).</summary>
    public static GuardDrainTestingRule GuardDrainRule => _guardDrainRule;

    /// <summary>The rule of every match started afterwards; a value outside the enum is refused and the rule stays.</summary>
    public static void UseGuardDrainRule(GuardDrainTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException(
                $"testing.guardDrain must be off, tenPerSecond or twentyFivePerSecond; the configuration gives {rule:D}.");
        _guardDrainRule = rule;
    }

    /// <summary>The start line of testing.guardDrain.</summary>
    public static string GuardDrainStartLine(GuardDrainTestingRule rule) =>
        $"Guard drain: {rule} (" + (rule switch
        {
            GuardDrainTestingRule.TenPerSecond => "a held Elemental Guard costs 10 Musou a second and ends at 0",
            GuardDrainTestingRule.TwentyFivePerSecond => "a held Elemental Guard costs 25 Musou a second and ends at 0",
            _ => "a held Elemental Guard costs no Musou",
        }) + ").";

    /// <summary>The Musou a held guard costs a second under a value of testing.guardDrain (0: none).</summary>
    public static double GuardDrainRateOf(GuardDrainTestingRule rule) => rule switch
    {
        GuardDrainTestingRule.TenPerSecond => GuardDrainTenPerSecond,
        GuardDrainTestingRule.TwentyFivePerSecond => GuardDrainPerSecond,
        _ => 0,
    };

    /// <summary>The Musou this match's held guards cost a second (testing.guardDrain when it was created; 0: none).</summary>
    private readonly double _guardDrainRate = GuardDrainRateOf(_guardDrainRule);

    private readonly byte[] _ownMotion = new byte[ArenaBattleCodec.RoleCount];
    private int _stanceTrace;

    /// <summary>
    /// The guard motions of the local player: 6 held U/O, 78 from a row with flag 0x8000000, 7..10 strafing in guard, 16 a blocked hit.
    /// </summary>
    public static bool IsGuardStance(byte motion) => motion is >= 6 and <= 10 or 16 or 78;

    /// <summary>A line when a player's own reported motion enters or leaves the guard (at most 120 per match).</summary>
    private void NoteStance(int participant, byte motion)
    {
        var was = _ownMotion[participant];
        _ownMotion[participant] = motion;
        if (IsGuardStance(was) == IsGuardStance(motion) || _stanceTrace++ >= 120)
            return;
        ConsoleLog.Info(IsGuardStance(motion)
            ? $"Arena match {Id}: p{participant} guard stance (motion {motion})."
            : $"Arena match {Id}: p{participant} leaves the guard stance (motion {was} -> {motion}).");
    }

    private readonly DateTimeOffset?[] _guardSince = new DateTimeOffset?[ArenaBattleCodec.RoleCount];
    private readonly bool[] _guardOn = new bool[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _guardDrainAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly double[] _guardDrainCarry = new double[ArenaBattleCodec.RoleCount];
    private int _guardTrace;

    public bool GuardOf(int participant) { lock (_gate) return _guardOn[participant]; }

    /// <summary>The status flags of event 39 the server knows for a player now.</summary>
    private DateTimeOffset? _openingBootsUntil;
    private uint StatusOf(int participant, DateTimeOffset now)
    {
        var flags = 0u;
        if (now < _attackUpUntil[participant]) flags |= AttackUpFlag;
        if (now < _defenseUpUntil[participant]) flags |= DefenseUpFlag;
        if (now < _speedUpUntil[participant] || now < _openingBootsUntil) flags |= SpeedUpFlag;
        if (now < _sealUntil[participant]) flags |= SealFlag;
        if (now < _advanceUntil[participant])
            flags |= AdvanceFlag | (_advanceType[participant] == ImmunityAdvanceType ? ElementImmunityFlag : 0);
        if (WindSlowOn || LieutenantBuffsOn) flags |= SlowStatusBits(participant, now);
        return flags;
    }

    /// <summary>C2S events 3 (the request and its end) and 4 (a counter the reporter's actor took) of one report.</summary>
    private void ObserveGuard(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var item in events)
        {
            if (item.Id == GuardRequestEvent && item.BodyLength == 1)
            {
                if (ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 1) == 1)
                    RequestGuard(participant);
                else
                    EndGuard(participant, "C2S 3 = 0", outbound);
            }
            else if (item.Id == GuardCounterEvent && item.BodyLength == 6)
                GuardCounter(participant, (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 5),
                    ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 5, 1), outbound);
        }
    }

    private void RequestGuard(int participant)
    {
        if (_guardSince[participant] is not null || _guardOn[participant])
            return;
        if (_down[participant] || _seats[participant] is not { Populated: true, Musou: { Value: > 0 } gauge })
        {
            if (_guardTrace++ < 60)
                ConsoleLog.Info($"Arena match {Id}: p{participant} Elemental Guard requested (C2S 3 = 1) and refused " +
                    $"({(_down[participant] ? "fallen" : "no Musou")}).");
            return;
        }
        _guardSince[participant] = _clock();
        if (_guardTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: p{participant} Elemental Guard requested (C2S 3 = 1), Musou {gauge.Value}/" +
                $"{gauge.Maximum}, echo in {GuardEchoWaitText} s.");
    }

    /// <summary>A request held for the match's echo wait: event 39 with the guard to every seat, event 38 to the others.</summary>
    private void GuardTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_openingBootsUntil is { } end && now >= end)
        {
            _openingBootsUntil = null;
            foreach (var runner in Participants)
            {
                var index = runner.Index;
                var flags = StatusOf(index, now) | (_guardOn[index] ? GuardFlag : 0);
                foreach (var listener in PopulatedSeats(-1))
                    Queue(outbound, listener.Participant, ArenaBattleCodec.Status(new ArenaBattleCodec.Events(),
                        ArenaBattleCodec.RoleOf(listener.Participant, index), flags));
            }
        }
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_guardDrainRate > 0 && _guardOn[p])
            {
                if (_quickStep && now - _guardDrainAt[p] < GaugeStep) continue;
                DrainHeldGuard(p, now, outbound);
                continue;
            }
            if (_guardSince[p] is not { } since || now - since < _guardEchoWait)
                continue;
            _guardSince[p] = null;
            if (_down[p] || _gone[p] || _seats[p] is not { Populated: true, Connected: true, Musou: { Value: > 0 } gauge })
                continue;
            _guardOn[p] = true;
            if (_guardDrainRate > 0)
            {
                _guardDrainAt[p] = now;
                _guardDrainCarry[p] = 0;
            }
            var flags = GuardFlag | StatusOf(p, now);
            var sent = new List<string>();
            foreach (var seat in PopulatedSeats(-1))
            {
                var role = ArenaBattleCodec.RoleOf(seat.Participant, p);
                var events = ArenaBattleCodec.Status(new ArenaBattleCodec.Events(), role, flags);
                if (seat.Participant != p)
                    if (SpawnedRoleEvents) AppendGauge(events, seat.Participant, p, gauge.Value); else
                    ArenaBattleCodec.Musou(events, role, gauge.Value);
                Queue(outbound, seat.Participant, events);
                sent.Add($"p{seat.Participant} role {role}");
            }
            if (_guardTrace++ < 60)
                ConsoleLog.Info($"Arena match {Id}: p{p} Elemental Guard on: event 39 flags 0x{flags:X6} to [{string.Join(", ", sent)}], " +
                    $"event 38 {gauge.Value} to the others.");
        }
    }

    /// <summary>A held guard under testing.guardDrain.</summary>
    private void DrainHeldGuard(int p, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_down[p] || _gone[p] || _seats[p] is not { Populated: true, Connected: true, Musou: { } gauge })
        {
            EndGuard(p, "inactive", outbound);
            return;
        }
        if (gauge.Value == 0)
        {
            EndGuard(p, "Musou 0", outbound);
            return;
        }
        var elapsed = Math.Max(0, (now - _guardDrainAt[p]).TotalSeconds);
        _guardDrainAt[p] = now;
        if (DrainGuardKeeps(p))
        {
            _guardDrainCarry[p] = 0;
            return;
        }
        _guardDrainCarry[p] += _guardDrainRate * elapsed;
        var amount = (int)Math.Floor(_guardDrainCarry[p]);
        if (amount <= 0)
            return;
        _guardDrainCarry[p] -= amount;
        gauge.Spend(amount);
        if (SpawnedRoleEvents) QueueGauge(outbound, p, p, gauge.Value); else
        Queue(outbound, p, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
        if (gauge.Value == 0)
            EndGuard(p, "Musou depleted by held guard", outbound);
    }

    /// <summary>The guard ends: event 39 without it to the others (the defender's client clears its own flag).</summary>
    private void EndGuard(int participant, string reason, Dictionary<long, List<byte[]>> outbound)
    {
        var pending = _guardSince[participant] is not null;
        _guardSince[participant] = null;
        if (!_guardOn[participant])
        {
            if (pending && _guardTrace++ < 60)
                ConsoleLog.Info($"Arena match {Id}: p{participant} Elemental Guard request ended before the echo ({reason}).");
            return;
        }
        _guardOn[participant] = false;
        var flags = StatusOf(participant, _clock());
        foreach (var seat in PopulatedSeats(participant))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Status(new ArenaBattleCodec.Events(),
                ArenaBattleCodec.RoleOf(seat.Participant, participant), flags));
        if (_guardTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: p{participant} Elemental Guard off ({reason}): event 39 flags 0x{flags:X6} to the others.");
    }

    /// <summary>
    /// C2S 4 from the owner of the countered actor, which may be an NPC owned by the defender's own client or a team-mate's: the named
    /// defender's guard countered it.
    /// </summary>
    private void GuardCounter(int reporter, int defender, uint flag, Dictionary<long, List<byte[]>> outbound)
    {
        if (defender is < 0 || defender >= ArenaBattleCodec.RoleCount || !_guardOn[defender] ||
            _seats[reporter] is not { Populated: true } || _seats[defender] is not { Musou: { } gauge })
        {
            if (_guardTrace++ < 60)
                ConsoleLog.Info($"Arena match {Id}: C2S 4 from p{reporter} naming p{defender} (flag {flag}) ignored.");
            return;
        }
        var before = gauge.Value;
        if (!DrainGuardKeeps(defender))
            gauge.Spend(Math.Max(1, gauge.Maximum * GuardCounterCostPercent / 100));
        foreach (var seat in PopulatedSeats(-1))
            if (SpawnedRoleEvents) QueueGauge(outbound, seat.Participant, defender, gauge.Value); else
            Queue(outbound, seat.Participant, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(),
                ArenaBattleCodec.RoleOf(seat.Participant, defender), gauge.Value));
        if (_guardTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: p{reporter} countered by p{defender}'s Elemental Guard (C2S 4 flag {flag}): " +
                $"Musou {before} -> {gauge.Value}.");
        if (gauge.Value == 0)
            EndGuard(defender, "Musou 0", outbound);
    }
}
