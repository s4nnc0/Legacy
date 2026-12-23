namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Event 8 of every Troops base with its reserve now, in one packet (none without a Troops base).</summary>
    private List<byte[]> LateTroopReserves(int sequence)
    {
        var events = new ArenaBattleCodec.Events();
        for (var index = 0; index < Rules.Bases.Count && index < Game.CampaignMeleeLayouts.MaximumBases; index++)
            if (_npcs.TroopBaseReserveOf(index) is >= 0 and var reserve)
                ArenaBattleCodec.TroopReserve(events, (byte)index, (byte)reserve);
        return events.Count > 0 ? [events.Build(sequence)] : [];
    }
}
