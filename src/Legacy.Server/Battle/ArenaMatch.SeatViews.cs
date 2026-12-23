using System.Collections.Frozen;

namespace Legacy.Server.Battle;

/// <summary>The NPC streaming of a seat that holds only the groups of its own view (testing.npcViews wide).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The records a second bind frees first: every NPC and lieutenant record (8..127; 0..7 are the participants').</summary>
    internal const int SweepFirst = NpcIds.First;

    /// <summary>The end of the records a second bind frees (the client's 128 records).</summary>
    internal const int SweepEnd = 128;

    /// <summary>At most this many lines of the seats' streaming a match (queued under the match lock, written after it).</summary>
    private const int SeatStreamLines = 100;

    /// <summary>
    /// Per seat: the groups whose S2C 29 its client was sent (layout object → the world ids it named), until their S2C 33.
    /// </summary>
    private readonly Dictionary<ushort, List<ushort>>?[] _seatShown = new Dictionary<ushort, List<ushort>>?[ArenaBattleCodec.RoleCount];

    /// <summary>Per seat: the layout object of each world id its client was sent in an S2C 29.</summary>
    private readonly Dictionary<ushort, ushort>?[] _seatShownId = new Dictionary<ushort, ushort>?[ArenaBattleCodec.RoleCount];

    /// <summary>Per seat: its next population follows a second bind in the match.</summary>
    private readonly bool[] _rebound = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>The formations that came back (their S2C 15 is owed before an S2C 29) and whose leader has not fallen since.</summary>
    private HashSet<ushort>? _returnedObjects;

    /// <summary>The troops base squads among <see cref="_returnedObjects"/>: the base and its owner when the squad came back.</summary>
    private Dictionary<ushort, (int Base, byte Owner)>? _returnedSquads;

    private FrozenSet<ushort>? _heldObjects;
    private bool _heldObjectsRead;
    private int _seatStreamLines;
    private long _seatVoidGroups;

    /// <summary>The groups of the seats' steps whose object the client does not hold, or that the seat's view gave no role.</summary>
    internal long SeatVoidGroups => Interlocked.Read(ref _seatVoidGroups);

    /// <summary>
    /// The seat's view step (the groups that enter and leave it), or its view from nothing at its population; unchanged under a phase
    /// without views.
    /// </summary>
    partial void SeatViewStep(int seat, DateTimeOffset now, bool population, ref ViewDelta delta);

    internal Func<int, bool, ViewDelta>? ViewDeltaHook { get; set; }

    internal NpcViewsPhase? WorldPhaseHook { get; set; }

    private (IReadOnlyList<ushort> Retired, IReadOnlyList<ArenaNpcGroup> Spawned) WorldStep(DateTimeOffset now)
    {
        if (WorldPhaseHook is not { } world)
            return _npcs.Stream(now, PlayerPlaces());
        var phase = _npcs.Phase;
        _npcs.Phase = world;
        try
        {
            return _npcs.Stream(now, PlayerPlaces());
        }
        finally
        {
            _npcs.Phase = phase;
        }
    }

    private ViewDelta SeatDelta(int seat, DateTimeOffset now, bool population)
    {
        if (ViewDeltaHook is { } hook)
            return hook(seat, population);
        var delta = ViewDelta.Empty;
        SeatViewStep(seat, now, population, ref delta);
        return delta;
    }

    /// <summary>One streaming step under the seats' views.</summary>
    private void StreamSeatViews(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_npcs.Groups == 0) return;
        var (retired, spawned) = WorldStep(now);
        spawned = WithoutGhosts(spawned);
        NoteReturned(_npcs.TakeRearms());
        NoteRespawns(now, spawned);
        if (retired.Count > 0 || spawned.Count > 0)
        {
            ReleaseReusedRoles(spawned, now, outbound);
            ForgetOwners(retired);
            ForgetPlaces(retired);
            ForgetTargets(retired, outbound);
            ForgetTargets(spawned.SelectMany(RolesOf).ToHashSet(), outbound);
            AssignOwners(spawned);
        }
        var returned = ReturnedNow();
        foreach (var seat in PopulatedSeats(-1))
        {
            var delta = SeatDelta(seat.Participant, now, population: false);
            var packets = new List<byte[]>();
            ObjectEventsForSeat(seat.Participant, seat.Sequence, packets);
            var (left, came) = SeatStep(seat.Participant, seat.Sequence, delta, retired, returned, now, packets);
            if (packets.Count > 0)
                Queue(outbound, seat.Participant, packets);
            if ((left > 0 || came > 0) && _seatStreamLines++ < SeatStreamLines)
                FieldLog($"NPC views: p{seat.Participant} step, {left} role(s) left, {came} group(s) came; it holds " +
                    $"{_seatShown[seat.Participant]?.Count ?? 0} group(s)");
        }
    }

    /// <summary>One seat's step list (appended to <paramref name="packets"/>).</summary>
    private (int Left, int Came) SeatStep(int seat, int sequence, ViewDelta delta, IReadOnlyList<ushort> retired,
        IReadOnlyList<ushort> returned, DateTimeOffset now, List<byte[]> packets)
    {
        var view = ViewOf(seat);
        var leaving = LeavingIds(seat, delta, retired);
        var roles = view.Retire(leaving);
        if (roles.Count > 0)
        {
            if (!_down[seat] && _target[seat] != NoActorTarget && roles.Contains(_target[seat]))
            {
                // The seat's panel showed a role that leaves: it shows none before the record is freed.
                _target[seat] = NoActorTarget;
                packets.Add(ArenaBattleCodec.Target(new ArenaBattleCodec.Events(), NoActorTarget).Build(sequence));
            }
            packets.AddRange(ArenaNpcField.PackedRetires(sequence, roles));
        }
        var came = new List<ArenaNpcGroup>();
        foreach (var group in delta.Entering)
        {
            if (ShowGroup(seat, group) is not { } shown)
                continue;
            // The group's S2C 29 builds a new actor in every record it names.
            if (!_down[seat] && _target[seat] != NoActorTarget && (shown.LeaderRole == _target[seat] || shown.SubordinateRoles.Contains(_target[seat])))
                PanelNone(seat, sequence, packets);
            var rearm = RearmPackets(sequence, [group], returned, seat);
            if (rearm.Count > 0) RetireDeadRecords(seat, sequence, group.Object.ObjectId, packets);
            packets.AddRange(rearm);
            if (OwnerEventsBound) BindGroup(seat, shown);
            packets.AddRange(StreamedGroup(sequence, shown));
            ForgetDeadRecords(seat, shown, group, now);
            came.Add(group);
        }
        packets.AddRange(Handovers(seat, sequence, came));
        packets.AddRange(HeldNpcHealth(seat, sequence, came));
        if (came.Count > 0)
            packets.Add(CampaignBattleCodec.BuildSimulationActivation(sequence));
        return (roles.Count, came.Count);
    }

    /// <summary>The seat's panel shows none: S2C 2 0x80.</summary>
    private void PanelNone(int seat, int sequence, List<byte[]> packets)
    {
        _target[seat] = NoActorTarget;
        packets.Add(ArenaBattleCodec.Target(new ArenaBattleCodec.Events(), NoActorTarget).Build(sequence));
    }

    /// <summary>The world ids that leave the seat.</summary>
    private List<ushort> LeavingIds(int seat, ViewDelta delta, IReadOnlyList<ushort> retired)
    {
        var leaving = new List<ushort>();
        if (_seatShown[seat] is not { } shown || _seatShownId[seat] is not { } shownId)
            return leaving;
        foreach (var (objectId, _) in delta.Leaving)
        {
            if (!shown.Remove(objectId, out var ids))
                continue;
            foreach (var id in ids)
            {
                if (!shownId.TryGetValue(id, out var holder) || holder != objectId)
                    continue;
                shownId.Remove(id);
                // A member the world freed this step (a formation's return frees its survivors) still stands on the client until this S2C
                // 33, as a living one does.
                if (_npcs.ObjectOf(id) == objectId && _npcs.HealthOf(id) > 0 || retired.Count > 0 && retired.Contains(id))
                    leaving.Add(id);
            }
        }
        foreach (var id in retired)
        {
            if (!shownId.Remove(id, out var objectId))
                continue;
            leaving.Add(id);
            if (shown.TryGetValue(objectId, out var ids))
            {
                ids.Remove(id);
                if (ids.Count == 0)
                    shown.Remove(objectId);
            }
        }
        return leaving;
    }

    /// <summary>
    /// The group as the seat's S2C 29 names it, now bound on the seat; null (and nothing bound) for an object the client does not hold or a
    /// group the seat's view gives no role.
    /// </summary>
    private CampaignNpcGroup? ShowGroup(int seat, ArenaNpcGroup group)
    {
        if (!ObjectHeld(group.Object.ObjectId) || ViewOf(seat).Render(group) is not { } shown)
        {
            Interlocked.Increment(ref _seatVoidGroups);
            return null;
        }
        if ((int)shown.LeaderRole is < NpcIds.First or >= SweepEnd || shown.SubordinateRoles.Any(role => (int)role is < NpcIds.First or >= SweepEnd))
        {
            // No record past the table: the view's roles go back without a packet (the client was sent nothing for them).
            ViewOf(seat).Retire(RolesOf(group));
            Interlocked.Increment(ref _seatVoidGroups);
            return null;
        }
        var groups = _seatShown[seat] ??= [];
        var ids = _seatShownId[seat] ??= [];
        var members = RolesOf(group).ToList();
        groups[group.Object.ObjectId] = members;
        foreach (var id in members)
            ids[id] = group.Object.ObjectId;
        return shown;
    }

    /// <summary>
    /// The client builds the group's records only for an object of its layout entry (unjudged when the entry cannot be read).
    /// </summary>
    private bool ObjectHeld(ushort objectId)
    {
        if (!_heldObjectsRead)
        {
            _heldObjects = S2CLayout.ValidObjects(S2CLayout.EntryOf(Rules.Mode, Rules.Map, Rules.Variant, 0, 0, 0));
            _heldObjectsRead = true;
        }
        return objectId <= S2CLayout.LastObject && (_heldObjects is null || _heldObjects.Contains(objectId));
    }

    /// <summary>The formations the world materialized again: their S2C 15 is owed to each seat before its S2C 29.</summary>
    private void NoteReturned(IReadOnlyList<ushort> rearms)
    {
        if (rearms.Count == 0)
            return;
        var returned = _returnedObjects ??= [];
        foreach (var objectId in rearms)
        {
            returned.Add(objectId);
            if (_npcs.TroopsBaseOf(objectId) is >= 0 and var troopsBase)
                (_returnedSquads ??= [])[objectId] = (troopsBase, _npcs.OwnerOf(troopsBase));
            // A formation that comes back again owes every seat a new S2C 15.
            if (objectId < ViewObjects)
                ForgetHad15Object(objectId);
        }
    }

    /// <summary>The formations that came back and whose leader has not fallen since.</summary>
    private List<ushort> ReturnedNow()
    {
        if (_returnedObjects is not { Count: > 0 } returned)
            return [];
        foreach (var objectId in _npcs.LeaderDownObjects())
            if (returned.Remove(objectId) && objectId < ViewObjects)
                ForgetHad15Object(objectId);
        ForgetTakenSquads(returned);
        return [.. returned];
    }

    /// <summary>A troops base's squad that came back leaves with its base's garrison when the base falls and never comes back.</summary>
    private void ForgetTakenSquads(HashSet<ushort> returned)
    {
        if (_returnedSquads is not { Count: > 0 } squads)
            return;
        List<ushort>? gone = null;
        foreach (var (objectId, squad) in squads)
            if (!returned.Contains(objectId) || _npcs.OwnerOf(squad.Base) != squad.Owner)
                (gone ??= []).Add(objectId);
        if (gone is null)
            return;
        foreach (var objectId in gone)
        {
            squads.Remove(objectId);
            var stood = returned.Remove(objectId);
            if (stood && objectId < ViewObjects)
                ForgetHad15Object(objectId);
        }
    }

    /// <summary>A seat bound again (02:06): its next population frees every record first; no S2C 15 stands for its client.</summary>
    private void ResetSeatView(int participant, bool rebind)
    {
        _rebound[participant] |= rebind;
        ForgetHad15(participant);
        _seatShown[participant]?.Clear();
        _seatShownId[participant]?.Clear();
    }

    /// <summary>S2C 33 for every record 8..127, 40 a packet (3 packets).</summary>
    internal static List<byte[]> SweepRecords(int sequence)
    {
        var roles = new List<byte>(SweepEnd - SweepFirst);
        for (var role = SweepFirst; role < SweepEnd; role++)
            roles.Add((byte)role);
        return [.. ArenaNpcField.PackedRetires(sequence, roles)];
    }

    /// <summary>The groups the seat's view woke at its population (their world ids are new); none under a phase without views.</summary>
    partial void WokenAtPopulation(ref IReadOnlyList<ArenaNpcGroup> woken);

    internal Func<int, IReadOnlyList<ArenaNpcGroup>>? WokenHook { get; set; }

    private IReadOnlyList<ArenaNpcGroup> PopulationWoken(int participant)
    {
        if (WokenHook is { } hook)
            return hook(participant);
        IReadOnlyList<ArenaNpcGroup> woken = [];
        WokenAtPopulation(ref woken);
        return woken;
    }

    internal Func<int, IReadOnlyList<ArenaNpcGroup>>? PopulationHook { get; set; }

    /// <summary>A seat's population under the seats' views (before its S2C 43).</summary>
    private List<byte[]> PopulateView(int participant, int sequence, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        var view = ViewOf(participant);
        var rebind = _rebound[participant];
        _rebound[participant] = false;
        view.Reset();
        ForgetHad15(participant);
        _seatShown[participant]?.Clear();
        _seatShownId[participant]?.Clear();
        ForgetDeadRecords(participant);
        var packets = new List<byte[]>();
        if (rebind)
        {
            // The sweep frees the record the seat's panel may still show from its last connection: the panel shows none before it, as for a
            // leaving role.
            if (!_down[participant] && _target[participant] is >= SweepFirst and < SweepEnd)
                PanelNone(participant, sequence, packets);
            packets.AddRange(SweepRecords(sequence));
        }
        var held = PopulationHook is { } hook ? hook(participant) : SeatDelta(participant, now, population: true).Entering;
        // An owner kept from an id's last tenant may be a seat that holds no record of the group, and a drop it left would come up with the
        // new group's fall.
        var woken = PopulationWoken(participant);
        if (woken.Count > 0)
        {
            ReleaseReusedRoles(woken, now, outbound);
            AssignOwners(woken);
        }
        packets.AddRange(HeldLeaderless(participant, sequence, held));
        PopulateObjectEvents(participant, sequence, packets);
        var came = new List<ArenaNpcGroup>();
        foreach (var group in held)
        {
            if (ShowGroup(participant, group) is not { } shown)
                continue;
            if (OwnerEventsBound) BindGroup(participant, shown);
            packets.Add(CampaignBattleCodec.BuildNpcGroup(sequence, shown));
            ForgetDeadRecords(participant, shown, group, now);
            came.Add(group);
        }
        // The seat claims only the groups its client builds (it owns them by their S2C 29).
        ClaimNearGroups(participant, came, outbound);
        packets.AddRange(Handovers(participant, sequence, came));
        packets.AddRange(LateLieutenants(participant, sequence, outbound));
        packets.AddRange(HeldNpcHealth(participant, sequence, came));
        if (_seatStreamLines++ < SeatStreamLines)
            FieldLog($"NPC views: p{participant} populates{(rebind ? " after a second bind (S2C 33 for records 8..127 first)" : "")}, " +
                $"{came.Count} of {held.Count} group(s) of its view");
        return packets;
    }

    /// <summary>S2C 63 for the groups among <paramref name="held"/> whose leader fell (in the world's order), 40 a packet.</summary>
    private List<byte[]> HeldLeaderless(int participant, int sequence, IReadOnlyList<ArenaNpcGroup> held)
    {
        var packets = new List<byte[]>();
        var objects = held.Select(group => group.Object.ObjectId).ToHashSet();
        var events = new ArenaBattleCodec.Events();
        foreach (var objectId in _npcs.LeaderDownObjects())
        {
            if (!objects.Contains(objectId) || !ObjectHeld(objectId))
                continue;
            ArenaBattleCodec.LeaderDown(events, objectId);
            if (events.Count < LifeEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        return packets;
    }

    /// <summary>S2C 37 for every hurt member of the groups the seat was just sent (in id order), by the seat's role, 40 a packet.</summary>
    private List<byte[]> HeldNpcHealth(int participant, int sequence, IReadOnlyList<ArenaNpcGroup> shown)
    {
        var packets = new List<byte[]>();
        var view = ViewOf(participant);
        var events = new ArenaBattleCodec.Events();
        foreach (var id in shown.SelectMany(RolesOf).Order())
        {
            var health = _npcs.HealthOf(id);
            if (health == 0 || health >= _npcs.MaximumOf(id) || !view.TryLocal(id, out var local))
                continue;
            ArenaBattleCodec.Health(events, local, ShownLife(id, health));
            if (events.Count < LifeEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        return packets;
    }
}
