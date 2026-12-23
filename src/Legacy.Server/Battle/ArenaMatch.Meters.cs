namespace Legacy.Server.Battle;

/// <summary>
/// The capture meters for a seat that populates late: its client starts every base at 0, so event 17 of every base whose meter moved
/// (<see cref="BaseCaptureMeter"/>) follows the groups.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// Event 15 (with a troops base's reserve first) of every returned formation among the groups, as StreamNpcs sends it.
    /// </summary>
    private List<byte[]> RearmPackets(int sequence, IReadOnlyList<ArenaNpcGroup> groups, IReadOnlyList<ushort> rearms, int seat = -1)
    {
        var packets = new List<byte[]>();
        foreach (var group in groups)
        {
            if (!rearms.Contains(group.Object.ObjectId))
                continue;
            if (seat >= 0 && Had15(seat, group.Object.ObjectId))
                continue;
            var rearm = new ArenaBattleCodec.Events();
            if (_npcs.TroopsBaseOf(group.Object.ObjectId) is >= 0 and var troopsBase)
                if (_npcs.ReservePool) ArenaBattleCodec.TroopReserve(rearm, (byte)troopsBase, _npcs.TroopReserveFor(group.Object.ObjectId)); else
                ArenaBattleCodec.TroopReserve(rearm, (byte)troopsBase, ArenaBattleCodec.TroopBaseReserve);
            packets.Add(ArenaBattleCodec.Rearm(rearm, group.Object.ObjectId).Build(sequence));
            if (seat >= 0) MarkHad15(seat, group.Object.ObjectId);
        }
        return packets;
    }

    /// <summary>Event 17 of every moved meter; with the captures replayed the late client holds the current owners.</summary>
    private List<byte[]> LateBaseMeters(int sequence, bool capturesReplayed)
    {
        var events = new ArenaBattleCodec.Events();
        for (var index = 0; index < Rules.Bases.Count && index < Game.CampaignMeleeLayouts.MaximumBases; index++)
            if (_npcs.MeterOf(index) is > 0 and var meter && (capturesReplayed || _npcs.OwnerOf(index) == Rules.Bases[index].Owner))
                ArenaBattleCodec.BaseMeter(events, (byte)index, meter);
        return events.Count > 0 ? [events.Build(sequence)] : [];
    }
}
