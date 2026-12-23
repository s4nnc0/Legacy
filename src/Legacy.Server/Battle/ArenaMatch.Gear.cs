using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The server's copy of what worn gear adds.</summary>
public sealed partial class ArenaMatch
{
    private GearStatLine GearOf(int participant) => Find(participant)?.Loadout?.Gear ?? GearStatLine.Zero;

    /// <summary>The Life base with the gear's Life (called by the constructor before the items and the temper).</summary>
    private void SeedGearLife()
    {
        foreach (var participant in Participants)
        {
            var gear = participant.Loadout?.Gear ?? GearStatLine.Zero;
            if (gear.IsZero)
                continue;
            var index = participant.Index;
            _maximum[index] = (ushort)Math.Clamp(_maximum[index] + gear.Life, 1, 0x640);
            _health[index] = _maximum[index];
            ConsoleLog.Info($"Arena match {Id}: p{index} gear {gear}: Life maximum {_maximum[index]}.");
        }
    }

    /// <summary>The gauge's maximum with the gear's Musou (called by <see cref="UseMusou"/>).</summary>
    private void SeedGearMusou(int participant, BattleMusouGauge? gauge)
    {
        if (gauge is not null && GearOf(participant).Musou is not 0 and var musou)
            gauge.RaiseMaximumBy(musou);
    }

    /// <summary>An NPC's hit: a sixteenth of the Life maximum without the gear's Life.</summary>
    private int NpcHitOn(int target) =>
        Math.Max(NpcDamageDivisor, _maximum[target] - GearOf(target).Life) / NpcDamageDivisor;

    /// <summary>The flat hit (a tenth of the Life maximum) without the gear's Life, as <see cref="NpcHitOn"/>.</summary>
    private int FlatTenthOf(int target) => Math.Max(10, _maximum[target] - GearOf(target).Life) / 10;

    private int ResistedLevels(int participant, int element) =>
        (participant >= 0 && Game.ArenaProtocol.GearResistRule == Configuration.GearResistTestingRule.Table
            ? (Find(participant)?.Loadout?.Resist ?? GearResist.None).PiecesOf(element)
            : 0) + SkillResistLevels(participant);

    public GearStatLine GearStatsOf(int participant) { lock (_gate) return GearOf(participant); }

    internal int NpcHitDamageOf(int target) { lock (_gate) return NpcHitOn(target); }
}
