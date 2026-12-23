using System.Numerics;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary><see cref="HealTestingRule"/>: the Life the server gives in a battle, one source per flag.</summary>
public sealed partial class ArenaMatch
{
    private static HealTestingRule _healRule = HealTestingRule.None;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseHealRule(HealTestingRule rule) => _healRule = rule;

    public static HealTestingRule HealRule => _healRule;

    private readonly HealTestingRule _heal = _healRule;

    /// <summary>
    /// Recovery Guard under <see cref="HealTestingRule.RecoveryGuard"/>: a blocked hit gives back a fiftieth of the maximum Life.
    /// </summary>
    public const int RecoveryGuardRetailDivisor = 50;

    private int RecoveryGuardRetailLife(int blocker) => Math.Max(1, _maximum[blocker] / RecoveryGuardRetailDivisor);

    internal Func<int, int?>? LifeLevelSeam { get; set; }

    /// <summary>The span of one step of the heal family: every 2 s.</summary>
    public static readonly TimeSpan HealInterval = TimeSpan.FromSeconds(2);

    /// <summary>A recipient seen at the tick whose stamp is later than now − this one is still the same run of a source.</summary>
    private static readonly TimeSpan HealContinuity = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The heal family's step at Life upgrade level L, ⌊L/2⌋ + 1, the Elixir's own (<see cref="BattleSupportItems.ElixirLife"/>).
    /// </summary>
    public static int HealStep(int lifeLevel) => Math.Max(0, lifeLevel) / 2 + 1;

    private int HealLifeLevel(int participant) => LifeLevelSeam?.Invoke(participant) ?? _temperLevel[Slot(participant, TemperStat.Life)];

    private const int HealTraceLimit = 40;
    private int _healTrace;

    private void HealTrace(string line)
    {
        if (_healTrace++ < HealTraceLimit)
            AuthorityLine(line);
    }

    private readonly DateTimeOffset[] _allyRegenNext = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _allyRegenSeen = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _sacrificeNext = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _sacrificeSeen = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    private bool AllyRegenRetail(int user, byte type, int mate, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!_heal.HasFlag(type == ProtectAdvance ? HealTestingRule.Protect : HealTestingRule.Sacrifice))
            return false;
        if (_allyRegenSeen[mate] <= now - HealContinuity)
        {
            _allyRegenNext[mate] = now + HealContinuity;
            HealTrace($"p{mate} regenerates from p{user}'s {(type == ProtectAdvance ? "Protect" : "Sacrifice")}: heal " +
                $"+{HealStep(HealLifeLevel(mate))} every 2 s (Life level {HealLifeLevel(mate)}), Life {_health[mate]}/{_maximum[mate]}.");
        }
        _allyRegenSeen[mate] = _nextAdvanceTick;
        if (now < _allyRegenNext[mate])
            return true;
        _allyRegenNext[mate] += HealInterval;
        HealPlayer(mate, HealStep(HealLifeLevel(mate)) * (type == ProtectAdvance ? AssistOf(mate) : 1), outbound);
        return true;
    }

    private void SacrificeLossRetail(int user, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_sacrificeSeen[user] <= now - HealContinuity)
            _sacrificeNext[user] = now + HealContinuity;
        _sacrificeSeen[user] = _nextAdvanceTick;
        if (now < _sacrificeNext[user])
            return;
        _sacrificeNext[user] += HealInterval;
        if (_health[user] <= 1)
            return;
        _health[user] = (ushort)Math.Max(1, _health[user] - HealStep(HealLifeLevel(user)));
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                ArenaBattleCodec.RoleOf(seat.Participant, user), _health[user]));
    }

    /// <summary>The start line: the flags and what each changes; a flag whose parent rule is off is named as without effect.</summary>
    public static string HealStartLine(HealTestingRule heal, AdvanceEffectsTestingRule advanceEffects, GuardAdvancesTestingRule guardAdvances)
    {
        if (heal == HealTestingRule.None)
            return "Heal: None (every source unchanged: a base max × urns / 4 / 50 a second, Protect, Sacrifice and Rally a fiftieth of " +
                   "the maximum a second, Recovery Guard a twentieth a block).";
        var parts = new List<string>();
        var advances = advanceEffects == AdvanceEffectsTestingRule.Table;
        var guards = guardAdvances == GuardAdvancesTestingRule.Table;
        if ((heal & (HealTestingRule.Bases | HealTestingRule.BasesByLife)) != 0)
            parts.Add(heal.HasFlag(HealTestingRule.BasesByLife)
                ? "a base heals urns × (Life level / 2 + 1) × its factor on one clock every 2 s"
                : "a base heals max × urns × its factor / 160 on one clock every 2 s");
        if (heal.HasFlag(HealTestingRule.Protect))
            parts.Add("Protect gives each teammate Life level / 2 + 1 every 2 s, users not added up" + (advances ? "" : " (no effect: advanceEffects is off)"));
        if (heal.HasFlag(HealTestingRule.Sacrifice))
            parts.Add("Sacrifice gives each teammate Life level / 2 + 1 every 2 s and the user loses as much, never below 1" +
                      (advances ? "" : " (no effect: advanceEffects is off)"));
        if (heal.HasFlag(HealTestingRule.RecoveryGuard))
            parts.Add($"Recovery Guard heals a {RecoveryGuardRetailDivisor}th of the maximum a block" + (guards ? "" : " (no effect: guardAdvances is off)"));
        if (heal.HasFlag(HealTestingRule.Rally))
            parts.Add("Rally shows 8 Life more on each NPC of the team every 2 s, users not added up" + (advances ? "" : " (no effect: advanceEffects is off)"));
        return $"Heal: {heal} ({string.Join("; ", parts)}).";
    }

    /// <summary>
    /// The base heal of a tick under <see cref="HealTestingRule.Bases"/>: max × intact urns × the factor / this, i.e. a quarter of max / 40
    /// per urn (≈ 4 Life a tick at max ≈ 155 with four urns).
    /// </summary>
    public const int BaseHealDivisor = 160;

    private DateTimeOffset _baseHealNext;
    private readonly double[] _baseHealCredit = new double[ArenaBattleCodec.RoleCount];

    private bool HealsInBasesRetail(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if ((_heal & (HealTestingRule.Bases | HealTestingRule.BasesByLife)) == 0)
            return false;
        if (Rules.Bases.Count == 0)
            return true;
        if (now >= _nextRecovery)
        {
            var seconds = _nextRecovery == default ? 1 : Math.Max(1, (now - _nextRecovery + RecoveryInterval).TotalSeconds);
            _nextRecovery = now + RecoveryInterval;
            RecoverNpcsInBases(seconds, outbound);
        }
        if (_baseHealNext == default)
            _baseHealNext = now + HealInterval;
        var due = now >= _baseHealNext;
        if (due)
            do _baseHealNext += HealInterval; while (_baseHealNext <= now);
        var byLife = _heal.HasFlag(HealTestingRule.BasesByLife);
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            var seat = _seats[p];
            var home = seat is { Populated: true, Connected: true } && !_down[p] && !_gone[p] ? HomeBaseOf(participant) : null;
            var intact = home is null ? 0 : UrnsPerBase - BitOperations.PopCount(_urnsBroken[home.Index]);
            if (home is null || intact <= 0 || _health[p] >= _maximum[p])
            {
                if (_recoveringIn[p] >= 0)
                    AuthorityLine($"p{p} stopped recovering in base {_recoveringIn[p]}: Life {_health[p]}/{_maximum[p]}, +{_recovered[p]} Life.");
                _recoveringIn[p] = -1;
                _baseHealCredit[p] = 0;
                _recovered[p] = 0;
                continue;
            }
            var factor = RecoveryFactorOf(home) * AssistOf(p);
            var level = HealLifeLevel(p);
            var amount = byLife ? (double)intact * HealStep(level) * factor : (double)_maximum[p] * intact * factor / BaseHealDivisor;
            if (_recoveringIn[p] != home.Index)
            {
                _recoveringIn[p] = home.Index;
                AuthorityLine($"p{p} recovers in base {home.Index} (owner {_npcs.OwnerOf(home.Index)}, {intact} of 4 urns, element " +
                    $"{BaseElement(home.Index)}{(home.IsSupply ? ", supply" : "")}, tier {Tier}, x{factor}): heal bases +{amount:0.##} every 2 s " +
                    (byLife ? $"(Life level {level})." : $"(max {_maximum[p]})."));
            }
            if (!due)
                continue;
            _baseHealCredit[p] += amount;
            var whole = (int)_baseHealCredit[p];
            if (whole <= 0)
                continue;
            _baseHealCredit[p] -= whole;
            var before = _health[p];
            HealPlayer(p, whole, outbound);
            _recovered[p] += _health[p] - before;
        }
        return true;
    }

    public const int RallyShownLife = 8;

    private readonly DateTimeOffset[] _rallyNext = new DateTimeOffset[2];
    private readonly DateTimeOffset[] _rallySeen = new DateTimeOffset[2];

    private void RallyRetail(int user, int team, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (team is < 0 or > 1)
            return;
        if (_rallySeen[team] <= now - HealContinuity)
        {
            _rallyNext[team] = now + HealContinuity;
            HealTrace($"team {team}'s NPCs regenerate from p{user}'s Rally: +{RallyShownLife} shown Life every 2 s.");
        }
        _rallySeen[team] = _nextAdvanceTick;
        if (now < _rallyNext[team])
            return;
        _rallyNext[team] += HealInterval;
        var healed = new List<(ushort Id, ushort Shown)>();
        for (var role = (int)NpcIds.First; role < _npcs.Capacity; role++)
        {
            var npc = (ushort)role;
            var health = _npcs.HealthOf(npc);
            if (_npcs.TeamOf(npc) != team || health == 0 || health >= _npcs.MaximumOf(npc))
                continue;
            if (!_npcs.TryHeal(npc, RallyTarget(npc, health) - health, out var after))
                continue;
            healed.Add((npc, ShownLife(npc, after)));
        }
        QueueNpcLives(healed, outbound);
    }

    private int RallyTarget(ushort npc, ushort health)
    {
        var maximum = _npcs.MaximumOf(npc);
        var target = Math.Min(ShownLife(npc, health) + RallyShownLife, ShownLife(npc, maximum));
        int low = health + 1, high = maximum;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ShownLife(npc, (ushort)middle) >= target)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }
}
