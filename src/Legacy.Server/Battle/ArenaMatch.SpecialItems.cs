using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The server's copy of the stats a participant's special item gives (<see cref="BattleSpecialItems"/>).</summary>
public sealed partial class ArenaMatch
{
    private static ushort SpecialItemOf(ArenaParticipant participant) => participant.Loadout?.SpecialItemId ?? 0;

    /// <summary>The Life maxima with the items.</summary>
    private void SeedItemMaxima()
    {
        foreach (var participant in Participants)
        {
            var bonus = BattleSpecialItems.Life(SpecialItemOf(participant));
            if (bonus == 0)
                continue;
            var index = participant.Index;
            _maximum[index] = (ushort)Math.Min(0x640, _maximum[index] + bonus);
            _health[index] = _maximum[index];
            ConsoleLog.Info($"Arena match {Id}: p{index} special item {SpecialItemOf(participant)}: Life maximum +{bonus} = {_maximum[index]}.");
        }
    }

    /// <summary>The gauge's maximum with the item.</summary>
    private void SeedItemMusou(int participant, BattleMusouGauge? gauge)
    {
        if (gauge is null || Find(participant) is not { } player)
            return;
        gauge.RaiseMaximumBy(BattleSpecialItems.Musou(SpecialItemOf(player)));
    }

    /// <summary>The Attack or Defense the item adds, before the ×2 timers.</summary>
    private int ItemAttack(int participant) => Find(participant) is { } player ? BattleSpecialItems.Attack(SpecialItemOf(player)) : 0;

    private int ItemDamage(int participant) => Find(participant) is { } player ? BattleSpecialItems.Damage(SpecialItemOf(player)) : 0;

    private int ItemDefense(int participant) => Find(participant) is { } player ? BattleSpecialItems.Defense(SpecialItemOf(player)) : 0;

    /// <summary>The Time Scroll (60) adds 0x12C ticks and the Eternity Scroll (61) 0x258 to every timed upgrade the ring gives.</summary>
    private TimeSpan ItemTimerBonus(int participant) =>
        Find(participant) is { } player ? TimeSpan.FromSeconds(BattleSpecialItems.TimerBonusTicks(SpecialItemOf(player)) / 60.0) : TimeSpan.Zero;
}
