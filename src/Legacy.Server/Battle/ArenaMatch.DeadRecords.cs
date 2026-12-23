namespace Legacy.Server.Battle;

/// <summary>
/// The dead records of a formation's members on each seat under the seats' views (testing.npcViews wide) go before the formation's S2C 15.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// The first lieutenant record (120 + p): the record of lieutenant p (S2C 32), an NPC role only while the match has none.
    /// </summary>
    private const int DeadRecordLieutenants = 120;

    /// <summary>
    /// [seat × <see cref="SweepEnd"/>]: the object + 1 whose dead member the seat's client keeps in the record, 0 for none.
    /// </summary>
    private ushort[]? _deadRecords;

    private long _deadRecordRetires;

    /// <summary>
    /// [seat × <see cref="SweepEnd"/>]: the time of the seat's last S2C 29 that named the record (default: none since the population).
    /// </summary>
    private DateTimeOffset[]? _deadRecordShownAt;

    /// <summary>[seat × <see cref="SweepEnd"/>]: at that S2C 29 the role's owner was another seat (whose S2C 30 followed the 29).</summary>
    private bool[]? _deadRecordOwnedBy;

    /// <summary>The S2C 33 sent for dead records before a formation's S2C 15, over the match.</summary>
    internal long DeadRecordRetires => Interlocked.Read(ref _deadRecordRetires);

    private void NoteDeadRecord(int seat, ushort id, byte local, ushort objectId)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount || local is < SweepFirst or >= SweepEnd || id >= _npcOwner.Length ||
            _seatShownId[seat] is not { } shown || !shown.ContainsKey(id))
            return;
        var owner = _npcOwner[id];
        var dead = objectId < ViewObjects && (owner >= 0 ? owner != seat || _transferTo[id] >= 0 : NamedSinceShown(seat, local, id));
        dead = MajorCorpse(seat, id, local, objectId, dead);
        if (!dead && _deadRecords is null)
            return;
        var records = _deadRecords ??= new ushort[ArenaBattleCodec.RoleCount * SweepEnd];
        records[seat * SweepEnd + local] = dead ? (ushort)(objectId + 1) : (ushort)0;
    }

    /// <summary>An S2C 29 to the seat names the group's records: each one's release (if dead) comes with it.</summary>
    private void ForgetDeadRecords(int seat, CampaignNpcGroup shown)
    {
        if (_deadRecords is not { } records || seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        if (shown.LeaderRole is >= SweepFirst and < SweepEnd)
            records[seat * SweepEnd + shown.LeaderRole] = 0;
        foreach (var role in shown.SubordinateRoles)
            if (role is >= SweepFirst and < SweepEnd)
                records[seat * SweepEnd + role] = 0;
    }

    private void ForgetDeadRecords(int seat, CampaignNpcGroup shown, ArenaNpcGroup group, DateTimeOffset now)
    {
        ForgetDeadRecords(seat, shown);
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var shownAt = _deadRecordShownAt ??= new DateTimeOffset[ArenaBattleCodec.RoleCount * SweepEnd];
        var ownedBy = _deadRecordOwnedBy ??= new bool[ArenaBattleCodec.RoleCount * SweepEnd];
        var view = ViewOf(seat);
        for (var index = 0; index <= group.SubordinateRoles.Count; index++)
        {
            var id = index < group.SubordinateRoles.Count ? group.SubordinateRoles[index] : group.LeaderRole;
            if (id >= _npcOwner.Length || !view.TryLocal(id, out var local) || local is < SweepFirst or >= SweepEnd)
                continue;
            var slot = seat * SweepEnd + local;
            shownAt[slot] = now;
            ownedBy[slot] = _npcOwner[id] >= 0 && _npcOwner[id] != seat;
        }
    }

    /// <summary>A role without an owner.</summary>
    private bool NamedSinceShown(int seat, byte local, ushort id)
    {
        if (_deadRecordShownAt is not { } shownAt || _deadRecordOwnedBy is not { } ownedBy)
            return true;
        var slot = seat * SweepEnd + local;
        return ownedBy[slot] || _ownerSince[id] >= shownAt[slot];
    }

    /// <summary>A seat's population: its client's records are the scene's new ones, or every one was freed (a second bind).</summary>
    private void ForgetDeadRecords(int seat)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        if (_deadRecords is { } records)
            Array.Clear(records, seat * SweepEnd, SweepEnd);
        if (_deadRecordShownAt is { } shownAt)
            Array.Clear(shownAt, seat * SweepEnd, SweepEnd);
        if (_deadRecordOwnedBy is { } ownedBy)
            Array.Clear(ownedBy, seat * SweepEnd, SweepEnd);
    }

    /// <summary>The object events' S2C 15 of the object to the seat comes next.</summary>
    private void RetireDeadRecordsBefore15(int seat, int sequence, ushort objectId, List<byte[]> packets, ref ArenaBattleCodec.Events? events)
    {
        if (!HoldsDeadRecords(seat, objectId))
            return;
        if (events is not null)
        {
            packets.Add(events.Build(sequence));
            events = null;
        }
        RetireDeadRecords(seat, sequence, objectId, packets);
    }

    /// <summary>Whether the seat's client keeps a dead record of the object.</summary>
    private bool HoldsDeadRecords(int seat, ushort objectId)
    {
        if (_majorCorpseAt is not null) ExpireMajorCorpses(seat);
        if (_deadRecords is not { } records || seat is < 0 or >= ArenaBattleCodec.RoleCount || objectId >= ViewObjects)
            return false;
        for (var role = SweepFirst; role < SweepEnd; role++)
            if (records[seat * SweepEnd + role] == objectId + 1)
                return true;
        return false;
    }

    /// <summary>Before the object's S2C 15 to the seat.</summary>
    private void RetireDeadRecords(int seat, int sequence, ushort objectId, List<byte[]> packets)
    {
        if (!HoldsDeadRecords(seat, objectId))
            return;
        var records = _deadRecords!;
        var lieutenants = _npcs.LieutenantRecordsNow();
        var roles = new List<byte>();
        for (var role = SweepFirst; role < SweepEnd; role++)
        {
            var slot = seat * SweepEnd + role;
            if (records[slot] != objectId + 1)
                continue;
            records[slot] = 0;
            if (role < DeadRecordLieutenants || (lieutenants >> (role - DeadRecordLieutenants) & 1) == 0)
                roles.Add((byte)role);
        }
        if (roles.Count == 0)
            return;
        if (!_down[seat] && _target[seat] != NoActorTarget && roles.Contains(_target[seat]))
            PanelNone(seat, sequence, packets);
        packets.AddRange(ArenaNpcField.PackedRetires(sequence, roles));
        Interlocked.Add(ref _deadRecordRetires, roles.Count);
    }

    private void RetireDeadRecordsBeforeRebuild(IReadOnlyList<ushort> garrison, Dictionary<long, List<byte[]>> outbound)
    {
        if (_deadRecords is null || garrison.Count == 0)
            return;
        foreach (var seat in PopulatedSeats(-1))
        {
            List<byte[]>? packets = null;
            foreach (var objectId in garrison)
                if (HoldsDeadRecords(seat.Participant, objectId))
                    RetireDeadRecords(seat.Participant, seat.Sequence, objectId, packets ??= []);
            if (packets is { Count: > 0 })
                Queue(outbound, seat.Participant, packets);
        }
    }
}
