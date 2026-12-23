using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>C2S event 46, the blocked hit of <see cref="GuardAdvancesTestingRule"/>.</summary>
public sealed partial class ArenaMatch
{
    private static GuardAdvancesTestingRule _guardAdvancesRule = GuardAdvancesTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseGuardAdvancesRule(GuardAdvancesTestingRule rule) => _guardAdvancesRule = rule;

    public static GuardAdvancesTestingRule GuardAdvancesRule => _guardAdvancesRule;

    private readonly GuardAdvancesTestingRule _guardAdvances = _guardAdvancesRule;

    public const int GuardedHitEvent = 46;
    public const int GuardedHitBits = 59;

    /// <summary>Recovery Guard ("STRONG SHIELD"): the client also doubles Defense.</summary>
    public const byte RecoveryGuardAdvance = BattleAdvanceStats.DefenseTwice;

    /// <summary>Berserk ("BREAKER").</summary>
    public const byte BerserkAdvance = 40;

    /// <summary>A block under Recovery Guard gives back a twentieth of the maximum Life.</summary>
    public const int RecoveryGuardDivisor = 20;

    /// <summary>Drain Guard (Ogre's Fist / Dragon Barbs); the client gives its block the spark 0x26C and nothing else.</summary>
    public const byte DrainGuardAdvance = 44;

    private int _guardedTrace;

    private bool GuardAdvancesOn => _guardAdvances == GuardAdvancesTestingRule.Table;

    private bool DrainGuardKeeps(int defender) => GuardAdvancesOn && AdvanceInForce(defender) == DrainGuardAdvance;

    /// <summary>A counter report (flag 0x40) of a Drain Guard defender.</summary>
    private bool DrainGuardCounter(int attacker, byte flags) =>
        (flags & GuardCounterHitFlag) != 0 && GuardAdvancesOn && AdvanceInForce(attacker) == DrainGuardAdvance;

    /// <summary>The counter rules of the reported hit: <see cref="CounterWithoutElement(byte)"/> or a Drain Guard counter.</summary>
    private bool CounterWithoutElement(int attacker, byte flags) => CounterWithoutElement(flags) || DrainGuardCounter(attacker, flags);

    private void DrainGuardDrain(int attacker, int target, bool fell, Dictionary<long, List<byte[]>> outbound)
    {
        if (fell || _reportedHit is not { } hit || !DrainGuardCounter(attacker, hit.Flags) || _seats[target] is not { Musou: { Active: false } gauge })
            return;
        var before = gauge.Value;
        gauge.Spend(Math.Max(1, gauge.Maximum * GuardCounterCostPercent / 100));
        if (gauge.Value == before)
            return;
        _musouDirty[target] = true;
        if (_guardedTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: p{attacker}'s Drain Guard counter drains p{target}: Musou {before} -> {gauge.Value}.");
        if (gauge.Value == 0 && _guardOn[target])
            EndGuard(target, "Musou 0 (Drain Guard)", outbound);
    }

    /// <summary>Every event 46 of a report: the relay, the heal and Berserk's damage.</summary>
    private void ObserveGuardedHits(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<int, ArenaBattleCodec.Events> relays, ArenaBattleCodec.Events own, Dictionary<long, List<byte[]>> outbound)
    {
        if (_guardAdvances != GuardAdvancesTestingRule.Table)
            return;
        foreach (var item in events)
        {
            if (item.Id != GuardedHitEvent || item.BodyLength != GuardedHitBits)
                continue;
            var at = item.BodyOffset;
            var wire = (byte)ArenaBattleCodec.ReadBits(payload, at, 7);
            var role = RoleIn(participant, wire);
            var ownRole = role == 0;
            if (!ownRole && (!ArenaNpcField.IsNpcRole(role) || _npcOwner[role] != participant))
                continue;
            if (!ownRole) NoteRelayed(role, _clock());
            if (OwnerEventsBound && !ownRole) RelayBoundFacing(participant, role, payload, at, relays); else
            if (SpawnedRoleEvents && ownRole) RelayOwnFacing(participant, payload, at, relays); else
            foreach (var other in PopulatedSeats(participant))
                if (TryRelayRole(other.Participant, participant, role, ownRole, out var local))
                    ArenaBattleCodec.RelayFacing(RelayTo(relays, other.Participant), local, payload, at);
            GuardedHit(participant, wire, (byte)ArenaBattleCodec.ReadBits(payload, at + 31, 7),
                (byte)ArenaBattleCodec.ReadBits(payload, at + 38, 8), (byte)ArenaBattleCodec.ReadBits(payload, at + 46, 2),
                (ushort)ArenaBattleCodec.ReadBits(payload, at + 48, 11), own, outbound);
        }
    }

    private void GuardedHit(int reporter, byte role, byte attackerRole, byte motion, byte kind, ushort attack,
        ArenaBattleCodec.Events own, Dictionary<long, List<byte[]>> outbound)
    {
        var blocker = role == 0 ? reporter : -1;
        var attacker = kind != 2 && attackerRole < ArenaBattleCodec.RoleCount ? ArenaBattleCodec.ParticipantOf(reporter, attackerRole) : -1;
        var recovery = blocker >= 0 && AdvanceInForce(blocker) == RecoveryGuardAdvance;
        var berserk = motion != 0 && attacker >= 0 && attacker != blocker && AdvanceInForce(attacker) == BerserkAdvance;
        var lifeBefore = blocker >= 0 ? _health[blocker] : 0;
        if (berserk)
        {
            // The blocked move lands as an unblocked one: the same power row (motion, attack id), no element flag.
            _reportedHit = new ClientHitDetail(motion, 0, kind, attack, 0);
            Hit(reporter, HitIn(reporter, new ClientCombatEvent(GuardedHitEvent, attackerRole, role)), own, outbound);
            _reportedHit = null;
            _vorpal = null;
        }
        var healed = 0;
        if (recovery && !_down[blocker] && _health[blocker] > 0)
        {
            var before = _health[blocker];
            if (_heal.HasFlag(HealTestingRule.RecoveryGuard)) HealPlayer(blocker, RecoveryGuardRetailLife(blocker), outbound); else
            HealPlayer(blocker, Math.Max(1, _maximum[blocker] / RecoveryGuardDivisor), outbound);
            healed = _health[blocker] - before;
        }
        if (_guardedTrace++ < 60)
            ConsoleLog.Info($"Arena match {Id}: p{reporter} blocked a hit on role {role} (C2S 46: attacker role {attackerRole}" +
                $"{(attacker >= 0 ? $" = p{attacker}" : "")}, motion {motion}, attack {attack}){(berserk ? ", Berserk lands it" : "")}" +
                $"{(recovery ? $", Recovery Guard heals {healed}" : "")}" +
                $"{(blocker >= 0 ? $": Life {lifeBefore} -> {_health[blocker]}/{_maximum[blocker]}" : "")}.");
    }
}
