namespace Legacy.Server.Battle;

/// <summary>
/// The seats that do not hold a group (testing.npcViews wide), told what its layout object shows on the clients that hold it.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>No layout object (an id of no group).</summary>
    internal const ushort NoObject = ushort.MaxValue;

    /// <summary>Object events in a packet (as the Life events, <see cref="LifeEventsPerPacket"/>).</summary>
    private const int ObjectEventsPerPacket = 40;

    private byte[]? _objectShown;

    /// <summary>[object]: the fall of the object's group the seats that saw it were marked for.</summary>
    private byte[]? _objectTold;

    private readonly List<(ushort ObjectId, ArenaNpcField.ObjectFall Fall)> _objectFalls = [];

    private long _objectsSent63, _objectsSent20, _objectsSent15;

    /// <summary>
    /// Whether an event naming the NPC id goes to the seat, and its role there: the seat's view names it (<see cref="SeatView.TryLocal"/>);
    /// under the views only a seat that holds the id's group.
    /// </summary>
    private bool SeatShows(int seat, ushort id, out byte local) => SeatShows(seat, id, NoObject, out local);

    private bool SeatShows(int seat, ushort id, ushort objectId, out byte local)
    {
        if (!ViewOf(seat).TryLocal(id, out local))
            return false;
        return true;
    }

    private byte[] ObjectShown() => _objectShown ??= new byte[ArenaBattleCodec.RoleCount * ViewObjects];

    /// <summary>A member fell and its S2C 7 went to the seats of <paramref name="saw"/> (bit s = seat s).</summary>
    private void NoteObjectFall(ushort objectId, byte saw)
    {
        if (objectId >= ViewObjects)
            return;
        var told = _objectTold ??= new byte[ViewObjects];
        var now = _npcs.FallOf(objectId);
        if (now is ArenaNpcField.ObjectFall.LeaderDown or ArenaNpcField.ObjectFall.Down && told[objectId] < (byte)now)
            MarkObjectFall(objectId, now, saw, told);
    }

    private void MarkObjectFall(ushort objectId, ArenaNpcField.ObjectFall fall, byte saw, byte[] told)
    {
        told[objectId] = (byte)fall;
        ForgetHad15Object(objectId);
        if (fall != ArenaNpcField.ObjectFall.LeaderDown)
            return;
        var shown = ObjectShown();
        for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
            if ((saw >> seat & 1) != 0 && shown[seat * ViewObjects + objectId] < (byte)fall)
                shown[seat * ViewObjects + objectId] = (byte)fall;
    }

    /// <summary>A base fell and its event 6 went to every client.</summary>
    private void NoteGarrisonRebuilt(IReadOnlyList<ushort> garrison)
    {
        if (!ViewsOn)
            return;
        foreach (var objectId in garrison)
        {
            if (objectId >= ViewObjects)
                continue;
            if (_objectTold is { } told)
                told[objectId] = 0;
            if (_objectShown is { } shown)
                for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
                    shown[seat * ViewObjects + objectId] = (byte)ArenaNpcField.ObjectFall.Standing;
        }
    }

    /// <summary>The object events of the seat's step, first in its list.</summary>
    partial void ObjectEventsForSeat(int seat, int sequence, List<byte[]> packets)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var shown = ObjectShown();
        var told = _objectTold ??= new byte[ViewObjects];
        _npcs.ObjectFalls(_objectFalls);
        ArenaBattleCodec.Events? events = null;
        foreach (var (objectId, fall) in _objectFalls)
        {
            if (objectId >= ViewObjects)
                continue;
            var slot = seat * ViewObjects + objectId;
            var had = (ArenaNpcField.ObjectFall)shown[slot];
            if (events is { Count: >= ObjectEventsPerPacket - 1 })
            {
                packets.Add(events.Build(sequence));
                events = null;
            }
            switch (fall)
            {
                case ArenaNpcField.ObjectFall.Standing:
                    told[objectId] = 0;
                    if (had == ArenaNpcField.ObjectFall.Standing)
                        break;
                    shown[slot] = 0;
                    if (Had15(seat, objectId))
                        break;
                    RetireDeadRecordsBefore15(seat, sequence, objectId, packets, ref events);
                    events ??= new ArenaBattleCodec.Events();
                    if (_npcs.TroopsBaseOf(objectId) is >= 0 and var troopsBase)
                        ArenaBattleCodec.TroopReserve(events, (byte)troopsBase, _npcs.TroopReserveFor(objectId));
                    ArenaBattleCodec.Rearm(events, objectId);
                    MarkHad15(seat, objectId);
                    _objectsSent15++;
                    break;
                case ArenaNpcField.ObjectFall.LeaderDown when had == ArenaNpcField.ObjectFall.Standing:
                    ArenaBattleCodec.LeaderDown(events ??= new ArenaBattleCodec.Events(), objectId);
                    shown[slot] = (byte)fall;
                    _objectsSent63++;
                    break;
                case ArenaNpcField.ObjectFall.Down when had != ArenaNpcField.ObjectFall.Down:
                    ArenaBattleCodec.GroupDefeated(events ??= new ArenaBattleCodec.Events(), objectId);
                    shown[slot] = (byte)fall;
                    _objectsSent20++;
                    break;
            }
        }
        if (events is not null)
            packets.Add(events.Build(sequence));
    }

    /// <summary>The object events of a seat's population (its client's objects are the new scene's).</summary>
    partial void PopulateObjectEvents(int seat, int sequence, List<byte[]> packets)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var shown = ObjectShown();
        Array.Clear(shown, seat * ViewObjects, ViewObjects);
        _npcs.ObjectFalls(_objectFalls);
        var named = ObjectEventsNamed(packets);
        ArenaBattleCodec.Events? events = null;
        foreach (var (objectId, fall) in _objectFalls)
        {
            if (objectId >= ViewObjects || fall is not (ArenaNpcField.ObjectFall.LeaderDown or ArenaNpcField.ObjectFall.Down))
                continue;
            shown[seat * ViewObjects + objectId] = (byte)fall;
            if (named?.Contains(((fall == ArenaNpcField.ObjectFall.LeaderDown ? 63 : 20) << 16) | objectId) == true)
                continue;
            events ??= new ArenaBattleCodec.Events();
            if (fall == ArenaNpcField.ObjectFall.LeaderDown)
            {
                ArenaBattleCodec.LeaderDown(events, objectId);
                _objectsSent63++;
            }
            else
            {
                ArenaBattleCodec.GroupDefeated(events, objectId);
                _objectsSent20++;
            }
            if (events.Count < ObjectEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = null;
        }
        if (events is not null)
            packets.Add(events.Build(sequence));
    }

    private static HashSet<int>? ObjectEventsNamed(List<byte[]> packets)
    {
        HashSet<int>? named = null;
        List<(int Id, int Start)>? read = null;
        foreach (var packet in packets)
        {
            if (packet is not { Length: > 7 } || packet[0] != 0x65)
                continue;
            var payload = packet.AsSpan(7);
            (read ??= []).Clear();
            S2CLayout.TryRead(payload, read, out _);
            foreach (var (id, start) in read)
                if (id is 63 or 20)
                    (named ??= []).Add(id << 16 | (int)S2CLayout.Bits(payload, start + S2CLayout.IdBits, 10));
        }
        return named;
    }
}
