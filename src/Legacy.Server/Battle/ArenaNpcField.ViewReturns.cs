using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>A seat whose player stands this near to a returned formation's home must take it.</summary>
    public const int ReturnSeenRadius = GarrisonPinRadius;

    /// <summary>
    /// How long a return stays a seat's must: the exit on the seat's step (1 s), the local quarantine (<see cref="RoleQuarantine"/>, 2 s)
    /// and the step that takes it (1 s).
    /// </summary>
    public static readonly TimeSpan ReturnSeenHold = TimeSpan.FromSeconds(4);

    /// <summary>
    /// The hold of a value of testing.roleQuarantine: <see cref="ReturnSeenHold"/> under twoSeconds, else the exit on the seat's step (1
    /// s), that quarantine and the step that takes it (1 s).
    /// </summary>
    public static TimeSpan ReturnSeenHoldOf(RoleQuarantineTestingRule rule) =>
        rule == RoleQuarantineTestingRule.TwoSeconds ? ReturnSeenHold : RoleQuarantineOf(rule) + TimeSpan.FromSeconds(2);

    /// <summary>The hold of this field (testing.roleQuarantine when it was created).</summary>
    private readonly TimeSpan _returnSeenHold = ReturnSeenHoldOf(_roleQuarantineRule);

    private const int ReserveSeats = ArenaBattleCodec.RoleCount;

    /// <summary>The time each layout object's formation came back last (default: never).</summary>
    private readonly DateTimeOffset[] _returnedAt = new DateTimeOffset[ObjectLimit];

    /// <summary>Each seat's reserve of free roles, and whether it was started.</summary>
    private readonly int[] _seatReserve = new int[ReserveSeats];
    private readonly bool[] _seatReserveOn = new bool[ReserveSeats];

    /// <summary>Each seat's far exits whose roles are still in their quarantine: (free at, roles).</summary>
    private readonly List<(DateTimeOffset FreeAt, int Roles)>?[] _seatFarFreed = new List<(DateTimeOffset, int)>?[ReserveSeats];

    partial void ReserveStep(int seat, DateTimeOffset now, ref int reserveFree)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ReserveSeats)
            return;
        if (!KeepsReserve || SeatOfView(seat, now) is not { } state)
        {
            reserveFree = 0;
            return;
        }
        var reserve = state.First || !_seatReserveOn[seat] ? ReserveRoles : _seatReserve[seat];
        if (state.First)
            _seatFarFreed[seat]?.Clear();
        if (_seatFarFreed[seat] is { Count: > 0 } freed)
            for (var index = freed.Count - 1; index >= 0; index--)
                if (freed[index].FreeAt <= now)
                {
                    reserve += freed[index].Roles;
                    freed.RemoveAt(index);
                }
        reserve = Math.Max(0, Math.Min(Math.Min(reserve, ReserveRoles), state.Free));
        _seatReserve[seat] = reserve;
        _seatReserveOn[seat] = true;
        reserveFree = reserve;
    }

    partial void ReturnClass(int seat, ushort objectId, DateTimeOffset now, ref bool mandatory)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ReserveSeats || objectId >= _returnedAt.Length || _returnedAt[objectId] == default)
            return;
        var since = now - _returnedAt[objectId];
        if (since < TimeSpan.Zero || since >= _returnSeenHold || ExitGroupOf(objectId) is not { } group || group.LeaderDown || group.Defeated)
            return;
        if (SeatOfView(seat, now) is { } state && DistanceTo(group, state.Place) <= ReturnSeenRadius)
            mandatory = true;
    }

    /// <summary>The seat's reserve as its last step left it (0 before its first step, without the rule or the views).</summary>
    private int ReserveOf(int seat) => KeepsReserve && seat is >= 0 and < ReserveSeats && _seatReserveOn[seat] ? _seatReserve[seat] : 0;

    /// <summary>A far exit of the seat: its roles refill the seat's reserve once their quarantine has passed.</summary>
    private void NoteFarExit(int seat, int roles, DateTimeOffset freeAt)
    {
        if (!KeepsReserve || roles <= 0)
            return;
        var list = _seatFarFreed[seat] ??= [];
        if (list.Count < 64)
            list.Add((freeAt, roles));
    }

    /// <summary>A formation came back now (the seats that see its home must take it, <see cref="ReturnClass"/>).</summary>
    private void NoteViewReturn(Group group, DateTimeOffset now)
    {
        if (group.Source.ObjectId < _returnedAt.Length)
            _returnedAt[group.Source.ObjectId] = now;
    }

    /// <summary>Under the views: a kept formation's fallen ids no group took again, over every id of the world.</summary>
    private void RetireStaleWorld(Group group, List<ushort> retired)
    {
        for (var role = (int)NpcIds.First; role < _fallenObject.Length; role++)
            if (_fallenObject[role] == group.Source.ObjectId + 1 && _roleGroup[role] is null && !retired.Contains((ushort)role))
            {
                retired.Add((ushort)role);
                _fallenObject[role] = 0;
            }
    }

    /// <summary>The time the object's formation came back last under the views, or default.</summary>
    internal DateTimeOffset ReturnedAtOf(ushort objectId) => objectId < _returnedAt.Length ? _returnedAt[objectId] : default;
}
