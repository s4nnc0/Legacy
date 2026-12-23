using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The item effects only the server gives (<see cref="ServerItemTestingRule"/>, <see cref="BattleSupportItems"/>): Honor ×1.5 / ×2 of the
/// support items at the end, the Elixirs' Life every 2 s.
/// </summary>
public sealed partial class ArenaMatch
{
    private static ServerItemTestingRule _serverItemRule = ServerItemTestingRule.None;

    /// <summary>The rules of every match created afterwards (set once at start).</summary>
    public static void UseServerItemRule(ServerItemTestingRule rule) => _serverItemRule = rule;

    public static ServerItemTestingRule ServerItemRule => _serverItemRule;

    private readonly ServerItemTestingRule _serverItems = _serverItemRule;
    private readonly DateTimeOffset[] _nextElixir = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private int _elixirLines;

    /// <summary>The Honor of the Results, the receipt and the arena record, with the support item's factor.</summary>
    private int HonorWithSupport(ArenaOutcomeCode code, ArenaParticipant participant)
    {
        // testing.battleRewards retail: the match's one Honor of the participant, no support item factor (ArenaMatch.BattleRewards.cs).
        if (BattleRewardsOn) return RewardHonor(code, participant);
        // testing.supportEffects table: the base by battle mode, then the factor (ArenaMatch.SupportEffects.cs).
        if (SupportTableOn) return SupportTableHonor(code, participant);
        var honor = HonorOf(code, participant.Team);
        if ((_serverItems & ServerItemTestingRule.Honor) == 0)
            return honor;
        return BattleSupportItems.Honor(honor, participant.Loadout?.SupportItemId ?? 0);
    }

    private void LogSupportHonor(ArenaOutcomeCode code)
    {
        // testing.battleRewards retail: no factor is applied, so no factor line.
        if (BattleRewardsOn) return;
        if ((_serverItems & ServerItemTestingRule.Honor) == 0)
            return;
        foreach (var participant in Participants)
            if (participant.Loadout?.SupportItemId is { } support && BattleSupportItems.FactorText(support) is { } factor)
                ConsoleLog.Info($"Arena match {Id}: p{participant.Index} honor {SupportBase(code, participant)} → " +
                    $"{HonorWithSupport(code, participant)} (support item {support} × {factor}, truncated as in the Battle Report).");
    }

    /// <summary>Every tick: the Elixir holders standing below their maximum gain its Life every 2 s (event 37 to every seat).</summary>
    private void RegenerateItems(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if ((_serverItems & ServerItemTestingRule.Elixir) == 0)
            return;
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            var per = BattleSupportItems.ElixirLife(SpecialItemOf(participant), _temperLevel[Slot(p, TemperStat.Life)]) * AssistOf(p);
            if (per <= 0)
                continue;
            if (_seats[p] is not { Populated: true, Connected: true } || _down[p] || _gone[p])
            {
                _nextElixir[p] = default;
                continue;
            }
            if (_nextElixir[p] == default)
            {
                _nextElixir[p] = now + BattleSupportItems.ElixirInterval;
                continue;
            }
            if (now < _nextElixir[p])
                continue;
            _nextElixir[p] = now + BattleSupportItems.ElixirInterval;
            if (_health[p] >= _maximum[p])
                continue;
            _health[p] = (ushort)Math.Min(_maximum[p], _health[p] + per);
            foreach (var other in PopulatedSeats(-1))
                Queue(outbound, other.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(other.Participant, p), _health[p]));
            if (_elixirLines++ < 20)
                ConsoleLog.Info($"Arena match {Id}: p{p} Elixir (item {SpecialItemOf(participant)}, Life level " +
                    $"{_temperLevel[Slot(p, TemperStat.Life)]}): +{per} → {_health[p]}/{_maximum[p]}.");
        }
    }
}
