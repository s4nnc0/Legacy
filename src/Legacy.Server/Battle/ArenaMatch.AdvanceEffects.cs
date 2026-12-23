using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static AdvanceEffectsTestingRule _advanceEffectsRule = AdvanceEffectsTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseAdvanceEffectsRule(AdvanceEffectsTestingRule rule) => _advanceEffectsRule = rule;

    public static AdvanceEffectsTestingRule AdvanceEffectsRule => _advanceEffectsRule;

    private readonly AdvanceEffectsTestingRule _advanceEffects = _advanceEffectsRule;

    public const byte FuryAdvance = 18, RallyAdvance = 20, FortifyAdvance = 22, LeechAdvance = 27, ProtectAdvance = 29,
        WitherAdvance = 31, PerseveranceAdvance = 32;

    /// <summary>Fury's Musou a second.</summary>
    public const int FuryMusouPerSecond = 2;

    /// <summary>The regeneration of Protect, Rally and Sacrifice: a fiftieth of the maximum a second.</summary>
    public const int RegenDivisor = 50;

    /// <summary>Leech heals a fifth of the damage dealt.</summary>
    public const int LeechDivisor = 5;

    private DateTimeOffset _nextAdvanceTick;
    private readonly double[] _advanceCredit = new double[ArenaBattleCodec.RoleCount * 2];
    private readonly double[] _rallyCredit = new double[NpcIds.Capacity];
    private int _advanceTrace;

    private bool AdvanceEffectsOn => _advanceEffects == AdvanceEffectsTestingRule.Table;

    /// <summary>True when a player of <paramref name="team"/> has the advance in force.</summary>
    private bool TeamHasAdvance(int team, byte type)
    {
        foreach (var participant in Participants)
            if (participant.Team == team && !_down[participant.Index] && !_gone[participant.Index] && AdvanceInForce(participant.Index) == type)
                return true;
        return false;
    }

    /// <summary>Wither: another player's lock keeps this gauge from refilling (items excepted).</summary>
    private bool WitherLocks(int participant)
    {
        if (_witherLock == WitherLockTestingRule.Everyone) return AdvanceEffectsOn && AnyWither();
        if (!AdvanceEffectsOn)
            return false;
        foreach (var other in Participants)
            if (other.Index != participant && !_down[other.Index] && AdvanceInForce(other.Index) == WitherAdvance)
                return true;
        return false;
    }

    /// <summary>Fortify and Perseverance on a player's hit on an NPC of the defending side.</summary>
    private ushort DefendedNpcDamage(ushort role, ushort damage)
    {
        if (!AdvanceEffectsOn || damage == 0 || _npcs.SourceOfRole(role) is not { } source || source.Team is not (0 or 1))
            return damage;
        var team = source.Team;
        var result = (int)damage;
        if (source.Role == CampaignUnitRole.Captain && TeamHasAdvance(team, FortifyAdvance))
            result /= 2;
        if (_npcPlaced[role] && TeamHasAdvance(team, PerseveranceAdvance))
        {
            var (x, z) = _npcPlaces[role];
            if (BaseAtCell(x / 2500, z / 2500) is { } home && _npcs.OwnerOf(home.Index) == team + 1)
                result = result * 10 / 13;
        }
        return (ushort)Math.Max(1, result);
    }

    /// <summary>Leech: the attacker's hit on a living target heals it by a fifth of the damage dealt.</summary>
    private void LeechHeal(int attacker, int dealt, Dictionary<long, List<byte[]>> outbound)
    {
        if (!AdvanceEffectsOn || dealt <= 0 || attacker is < 0 or >= ArenaBattleCodec.RoleCount || _down[attacker] ||
            AdvanceInForce(attacker) != LeechAdvance)
            return;
        HealPlayer(attacker, Math.Max(1, dealt / LeechDivisor), outbound);
    }

    /// <summary>Event 37 of a player's new Life to every client.</summary>
    private void HealPlayer(int participant, int amount, Dictionary<long, List<byte[]>> outbound)
    {
        if (amount <= 0 || _down[participant] || _health[participant] == 0 || _health[participant] >= _maximum[participant])
            return;
        _health[participant] = (ushort)Math.Min(_maximum[participant], _health[participant] + amount);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                ArenaBattleCodec.RoleOf(seat.Participant, participant), _health[participant]));
    }

    /// <summary>Once a second: Fury, Protect, Sacrifice and Rally.</summary>
    private void AdvanceEffectsTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!AdvanceEffectsOn || now < _nextAdvanceTick)
            return;
        var seconds = _nextAdvanceTick == default ? 1 : Math.Max(1, (now - _nextAdvanceTick).TotalSeconds + 1);
        _nextAdvanceTick = now + TimeSpan.FromSeconds(1);
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_down[p] || _gone[p] && !_stand[p])
                continue;
            var type = AdvanceInForce(p);
            if (type == FuryAdvance && !WitherLocks(p) && _seats[p]?.Musou is { } gauge && gauge.Regenerate(FuryMusouPerSecond * (int)seconds))
                if (SpawnedRoleEvents) QueueGauge(outbound, p, p, gauge.Value); else
                Queue(outbound, p, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
            if (type == BattleAdvanceStats.Sacrifice && _heal.HasFlag(HealTestingRule.Sacrifice)) SacrificeLossRetail(p, now, outbound); else
            if (type == BattleAdvanceStats.Sacrifice && _health[p] > 1)
            {
                var loss = Credit(p, 0, _maximum[p] * seconds / RegenDivisor);
                if (loss > 0)
                {
                    _health[p] = (ushort)Math.Max(1, _health[p] - loss);
                    foreach (var seat in PopulatedSeats(-1))
                        Queue(outbound, seat.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                            ArenaBattleCodec.RoleOf(seat.Participant, p), _health[p]));
                }
            }
            // Protect and Sacrifice heal the user's teammates, not the user.
            foreach (var mate in Participants)
            {
                var m = mate.Index;
                if (m == p || mate.Team != participant.Team || type is not (ProtectAdvance or BattleAdvanceStats.Sacrifice))
                    continue;
                if (AllyRegenRetail(p, type, m, now, outbound)) continue;
                HealPlayer(m, Credit(m, 1, _maximum[m] * seconds / RegenDivisor * (type == ProtectAdvance ? AssistOf(m) : 1)), outbound);
            }
            if (type == RallyAdvance && _heal.HasFlag(HealTestingRule.Rally)) RallyRetail(p, participant.Team, now, outbound); else
            if (type == RallyAdvance)
                RallyNpcs(participant.Team, seconds, outbound);
        }
        if (_advanceTrace < 20 && Participants.Any(item => AdvanceInForce(item.Index) is FuryAdvance or ProtectAdvance or RallyAdvance or
                BattleAdvanceStats.Sacrifice or WitherAdvance))
        {
            _advanceTrace++;
            ConsoleLog.Info($"Arena match {Id}: advance effects: " + string.Join(", ", Participants.Select(item =>
                $"p{item.Index} {AdvanceInForce(item.Index)} Life {_health[item.Index]}/{_maximum[item.Index]} Musou " +
                $"{_seats[item.Index]?.Musou?.Value.ToString() ?? "-"}")) + ".");
        }
    }

    /// <summary>Whole points of a regeneration, the fractions kept per participant and kind (0 loss, 1 gain).</summary>
    private int Credit(int participant, int kind, double amount)
    {
        ref var credit = ref _advanceCredit[participant * 2 + kind];
        credit += amount;
        var whole = (int)credit;
        credit -= whole;
        return whole;
    }

    private void RallyNpcs(int team, double seconds, Dictionary<long, List<byte[]>> outbound)
    {
        var healed = new List<(ushort Id, ushort Shown)>();
        for (var role = (int)NpcIds.First; role < _npcs.Capacity; role++)
        {
            var npc = (ushort)role;
            if (_npcs.TeamOf(npc) != team || _npcs.HealthOf(npc) == 0 || _npcs.HealthOf(npc) >= _npcs.MaximumOf(npc))
                continue;
            _rallyCredit[npc] += (double)_npcs.MaximumOf(npc) * seconds / RegenDivisor;
            var whole = (int)_rallyCredit[npc];
            if (whole <= 0)
                continue;
            _rallyCredit[npc] -= whole;
            if (!_npcs.TryHeal(npc, whole, out var health))
                continue;
            healed.Add((npc, ShownLife(npc, health)));
        }
        QueueNpcLives(healed, outbound);
    }
}
