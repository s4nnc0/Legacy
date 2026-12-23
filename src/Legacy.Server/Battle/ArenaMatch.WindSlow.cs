using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static WindSlowTestingRule _windSlowRule = WindSlowTestingRule.Off;

    /// <summary>The rule of every match started afterwards (testing.windSlow, set once at start).</summary>
    public static void UseWindSlowRule(WindSlowTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.windSlow must be off, players or ownBase.");
        _windSlowRule = rule;
    }

    public static WindSlowTestingRule WindSlowRule => _windSlowRule;

    private readonly WindSlowTestingRule _windSlow = _windSlowRule;

    /// <summary>This match's rule is not <see cref="WindSlowTestingRule.Off"/>.</summary>
    private bool WindSlowOn => _windSlow != WindSlowTestingRule.Off;

    /// <summary>Element 4, wind.</summary>
    public const int WindElement = 4;

    /// <summary>Wind Ward, item 0x122.</summary>
    public const ushort WindWardItem = 290;

    /// <summary>Event 39 wire 0x800.</summary>
    public const uint SlowFlag = 0x800;

    /// <summary>The ticks one wind slow lasts: 7.5 s at the client's 60 a second.</summary>
    public const int WindSlowTicks = 450;

    /// <summary>The client's cap of the slow timer.</summary>
    public const int ClientSlowCap = 600;

    /// <summary>A top-up below this many ticks is not sent (a combo's later hits).</summary>
    public const int WindSlowLeast = 30;

    public const int ClientTicksPerSecond = 60;

    public static readonly TimeSpan WindSlowSpan = TimeSpan.FromSeconds((double)WindSlowTicks / ClientTicksPerSecond);

    /// <summary>The wind slow lines a match writes at most (queued, written after the match lock).</summary>
    public const int WindSlowTraceLines = 100;

    private readonly DateTimeOffset[] _slowFrom = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _slowUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private int _windSlowTrace;
    private int _slowsSent;
    private int _slowSeats;
    private int _slowRefreshSkips;
    private int _slowWard;
    private int _slowFrozen;
    private int _slowFell;
    private int _slowStatusCarried;

    /// <summary>The start line of testing.windSlow.</summary>
    public static string WindSlowStartLine(WindSlowTestingRule rule) =>
        rule == WindSlowTestingRule.OwnBase ? WindSlowOwnBaseStartLine() :
        $"Wind slow: {rule} (" + (rule == WindSlowTestingRule.Players
            ? $"a wind hit on a player that its own client reports with bit 0 sends event 58 kind 5 ({WindSlowTicks} ticks from the last " +
              $"hit, a top-up below {WindSlowLeast} not sent) to that player and every seat that got its event 32; Wind Ward, frozen and " +
              "fallen players excepted; event 39 carries 0x800 while it runs"
            : "a wind hit only blows the player away: no event 58, event 39 without 0x800") + ").";

    /// <summary>
    /// The ticks still on the clients' timer of the participant, as the server sent them, at 60 a second; none for a slow from before the
    /// participant's last fall.
    /// </summary>
    private int SlowTicksLeft(int participant, DateTimeOffset now) =>
        now >= _slowUntil[participant] || _slowFrom[participant] < _reviveAt[participant]
            ? 0
            : (int)Math.Ceiling((_slowUntil[participant] - now).Ticks * (double)ClientTicksPerSecond / TimeSpan.TicksPerSecond);

    private void SlowForWind(int attacker, int target, bool fell, bool victimSide, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!victimSide || _reportedHit is not { } hit || (hit.Flags & ElementHitFlag) == 0 || CounterWithoutElement(attacker, hit.Flags))
            return;
        if (ElementOf(attacker, hit, describe: false).Element != WindElement)
            return;
        var line = _windSlowTrace < WindSlowTraceLines;
        var hitName = line ? $"p{attacker} wind hit on p{target} (item {Find(attacker)?.Loadout?.SpecialItemId ?? 0})" : "";
        var ward = Find(target) is { } struck ? SpecialItemOf(struck) : (ushort)0;
        string? exception = null;
        if (fell || _down[target] || _gone[target])
        {
            _slowFell++;
            exception = "fell";
        }
        else if (BattleItemElements.Has(ward, WindWardItem))
        {
            _slowWard++;
            exception = $"Wind Ward (item {ward})";
        }
        else if (FrozenInReport(target))
        {
            _slowFrozen++;
            exception = $"frozen (C2S 16 state {OwnElementState(target)})";
        }
        if (exception is not null)
        {
            if (line && _windSlowTrace++ < WindSlowTraceLines)
                AuthorityLine($"{hitName} not slowed: {exception}.");
            return;
        }
        var ticks = WindSlowTicks - SlowTicksLeft(target, now);
        if (ticks < WindSlowLeast)
        {
            _slowRefreshSkips++;
            if (line && _windSlowTrace++ < WindSlowTraceLines)
                AuthorityLine($"{hitName}: slow refreshed only (+{ticks} ticks, below {WindSlowLeast}), not sent.");
            return;
        }
        SendSlow(target, ticks, now, hitName, line, outbound);
    }

    /// <summary>
    /// Event 58 kind 5 of the participant to its own seat and every seat that got its event 32; the slow runs 7.5 s from now.
    /// </summary>
    private void SendSlow(int participant, int ticks, DateTimeOffset now, string reason, bool line, Dictionary<long, List<byte[]>> outbound)
    {
        var sent = line ? new List<string>() : null;
        var held = line ? new List<string>() : null;
        foreach (var seat in PopulatedSeats(-1))
        {
            var viewer = seat.Participant;
            if (viewer != participant && !RoleBound(viewer, participant))
            {
                held?.Add($"p{viewer}: no event 32 of p{participant}");
                continue;
            }
            Queue(outbound, viewer, ArenaBattleCodec.TimedEffect(new ArenaBattleCodec.Events(), participant, ArenaBattleCodec.SlowEffect, (uint)ticks));
            _slowSeats++;
            sent?.Add(viewer == participant ? $"p{viewer} (struck)" : $"p{viewer}");
        }
        _slowsSent++;
        (_slowFrom[participant], _slowUntil[participant]) = (now, now + WindSlowSpan);
        if (line && _windSlowTrace++ < WindSlowTraceLines)
            AuthorityLine($"{reason}: event 58 slow {WindSlowTicks} ticks (+{ticks}) to [{string.Join(", ", sent!)}]" +
                (held!.Count > 0 ? $"; held from [{string.Join(", ", held)}]" : "") + ".");
    }

    /// <summary>
    /// Event 39 wire 0x800 while the participant's slow runs: not when it is down or gone, not for a slow from before its last fall and not
    /// while Advanced Upgrade type 30 is in force.
    /// </summary>
    private uint SlowStatusBits(int participant, DateTimeOffset now)
    {
        if (now >= _slowUntil[participant] || _down[participant] || _gone[participant] || _slowFrom[participant] < _reviveAt[participant] ||
            _advanceType[participant] == ImmunityAdvanceType && now < _advanceUntil[participant])
            return 0;
        _slowStatusCarried++;
        return SlowFlag;
    }

    /// <summary>One line at the end of a match that saw a wind slow or one of its exceptions.</summary>
    private void LogWindSlowSummary()
    {
        if (_windSlow == WindSlowTestingRule.Off || _slowsSent + _slowRefreshSkips + _slowWard + _slowFrozen + _slowFell == 0)
            return;
        ConsoleLog.Info($"Arena match {Id}: wind slow ({_windSlow}): {_slowsSent} event 58 to {_slowSeats} seat(s), {_slowRefreshSkips} " +
            $"refresh skip(s), {_slowWard} ward, {_slowFrozen} frozen, {_slowFell} fell; event 39 carried 0x800 {_slowStatusCarried} time(s).");
    }
}
