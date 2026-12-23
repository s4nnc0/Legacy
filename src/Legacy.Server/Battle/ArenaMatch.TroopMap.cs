namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Object events in a packet (as the Life events of a late seat).</summary>
    private const int MapEventsPerPacket = 40;

    /// <summary>The seats (bit p: seat p) a waiting event 20 rode to, by object, until the report or step sends the rest.</summary>
    private readonly Dictionary<ushort, int> _mapTold = [];

    /// <summary>A list about to go to a seat.</summary>
    private void RideMapDefeat(int participant, ArenaBattleCodec.Events events)
    {
        var role = events.LeadingRole(37);
        if (role < CampaignNpcPlanner.FirstNpcRole || _seats[participant] is not { Connected: true, Populated: true } ||
            _npcs.MapRideOf(role) is not { } objectId)
            return;
        var bit = 1 << participant;
        _mapTold.TryGetValue(objectId, out var told);
        if ((told & bit) != 0)
            return;
        ArenaBattleCodec.GroupDefeated(events, objectId);
        _mapTold[objectId] = told | bit;
    }

    /// <summary>After a report: event 20 of every formation it wiped, to every populated seat.</summary>
    private void QueueMapDefeats(Dictionary<long, List<byte[]>> outbound) =>
        QueueMapStep(_npcs.TakeMapStep([], []), outbound, -1, stale: false);

    /// <summary>A step's events to every populated seat but <paramref name="except"/>.</summary>
    private void QueueMapStep(ArenaNpcField.MapStep step, Dictionary<long, List<byte[]>> outbound, int except, bool stale)
    {
        if (!step.Empty)
            foreach (var seat in PopulatedSeats(except))
                Queue(outbound, seat.Participant, MapPackets(seat.Participant, seat.Sequence, step, stale));
        _mapTold.Clear();
    }

    /// <summary>One seat's packets of a step.</summary>
    private List<byte[]> MapPackets(int participant, int sequence, ArenaNpcField.MapStep step, bool stale)
    {
        var packets = stale && step.Stale.Count > 0 ? RetirePackets(participant, sequence, step.Stale) : new List<byte[]>();
        var events = new ArenaBattleCodec.Events();
        foreach (var objectId in step.Defeated)
        {
            // A seat the event 20 rode to (after the event 7 of the formation's last member) is not sent a second one.
            if (_mapTold.TryGetValue(objectId, out var told) && (told & 1 << participant) != 0)
                continue;
            ArenaBattleCodec.GroupDefeated(events, objectId);
            if (events.Count < MapEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        foreach (var (objectId, troopsBase) in step.Returned)
        {
            if (troopsBase >= 0)
                if (_npcs.ReservePool) ArenaBattleCodec.TroopReserve(events, (byte)troopsBase, _npcs.TroopReserveFor(objectId)); else
                ArenaBattleCodec.TroopReserve(events, (byte)troopsBase, ArenaBattleCodec.TroopBaseReserve);
            ArenaBattleCodec.Rearm(events, objectId);
            if (events.Count < MapEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        return packets;
    }

    /// <summary>A seat's population: event 20 of every formation that is down on every seat's map and not back.</summary>
    private List<byte[]> MapLatePackets(int sequence)
    {
        var packets = new List<byte[]>();
        var events = new ArenaBattleCodec.Events();
        foreach (var objectId in _npcs.MapDownObjects())
        {
            ArenaBattleCodec.GroupDefeated(events, objectId);
            if (events.Count < MapEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        return packets;
    }

    internal IReadOnlyList<ushort> DownFormationsHook() { lock (_gate) return _npcs.DownFormationsHook(); }
}
