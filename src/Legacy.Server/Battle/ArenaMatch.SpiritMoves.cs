using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>
    /// The hits of a transformed player use the general's action set in this battle (<see cref="SpiritsTestingRule.Moves"/>).
    /// </summary>
    private bool SpiritMovesOn => (_spirits & SpiritsTestingRule.Moves) != 0;

    /// <summary>The client shows the participant as its general now.</summary>
    private bool SpiritTransformed(int participant) =>
        (uint)participant < (uint)_advanceUntil.Length && Find(participant)?.Loadout?.SpecialItemId is { } item &&
        SpiritMoves.Transforms(_clock() < _advanceUntil[participant], _advanceType[participant], item, ConfigurationFlags, Rules.Mode,
            Rules.Map, Rules.Objective ?? ArenaBattleCodec.ConfrontMeleeType, 0);

    /// <summary>The action set of the general the participant is shown as now, or −1.</summary>
    private int SpiritSetOf(int participant) =>
        SpiritTransformed(participant) && Find(participant)?.Loadout is { } loadout ? SpiritMoves.GeneralSetOf(loadout.SpecialItemId) : -1;

    /// <summary>The Musou motions of that general's set, or null.</summary>
    private bool[]? SpiritMotionsOf(int participant) =>
        SpiritTransformed(participant) && Find(participant)?.Loadout is { } loadout ? SpiritMoves.GeneralMusouMotionsOf(loadout.SpecialItemId) : null;
}
