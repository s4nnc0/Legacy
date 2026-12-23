using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static CaptureFallTestingRule _captureFallRule = CaptureFallTestingRule.Vanish;

    public static void UseCaptureFallRule(CaptureFallTestingRule rule) => _captureFallRule = rule;

    public static CaptureFallTestingRule CaptureFallRule => _captureFallRule;

    public static readonly TimeSpan CaptureFallClear = TimeSpan.FromSeconds(3);

    /// <summary>Roles of a fall event packet: 25 + 14 bits each, 20 to a packet (about 100 bytes).</summary>
    public const int FallsPerPacket = 20;

    private const int PendingFallLimit = 128;

    private readonly CaptureFallTestingRule _captureFall = _captureFallRule;
    private readonly ushort[] _fallRole = new ushort[PendingFallLimit];
    private readonly DateTimeOffset[] _fallDue = new DateTimeOffset[PendingFallLimit];
    private int _fallCount;

    /// <summary>
    /// Under the views: each seat's fallen records waiting for their event 33 (the seat, the id, its role there, the layout object of the
    /// id's group at the fall or none, the time).
    /// </summary>
    private readonly List<(int Seat, ushort Id, byte Local, ushort? Object, DateTimeOffset Due)> _seatFalls = [];
    private int _fallTrace;

    /// <summary>The packets a captured base's retired ids go in, for one seat (its roles for them).</summary>
    private IEnumerable<byte[]> CaptureRetirePackets(int participant, int sequence, IReadOnlyList<ushort> retired)
    {
        var view = ViewOf(participant);
        if (ViewsOn)
            retired = [.. retired.Where(id => SeatShows(participant, id, out _))];
        return _captureFall == CaptureFallTestingRule.Fall
            ? FallPackets(sequence, view.Locals(retired))
            : view.Retire(retired).Select(role => CampaignBattleCodec.BuildRetire(sequence, role));
    }

    /// <summary>Event 37 with 0 Life and event 7 for each role, <see cref="FallsPerPacket"/> roles to a packet.</summary>
    public static IEnumerable<byte[]> FallPackets(int sequence, IReadOnlyList<byte> roles)
    {
        for (var start = 0; start < roles.Count; start += FallsPerPacket)
        {
            var events = new ArenaBattleCodec.Events();
            for (var index = start; index < Math.Min(roles.Count, start + FallsPerPacket); index++)
            {
                ArenaBattleCodec.Health(events, roles[index], 0);
                ArenaBattleCodec.Defeat(events, roles[index]);
            }
            yield return events.Build(sequence);
        }
    }

    /// <summary>The fallen roles wait for their event 33.</summary>
    private void NoteCaptureFalls(IReadOnlyList<ushort> retired, DateTimeOffset now)
    {
        if (_captureFall != CaptureFallTestingRule.Fall)
            return;
        if (ViewsOn)
        {
            NoteSeatFalls(retired, now);
            return;
        }
        foreach (var role in retired)
        {
            if (_fallCount >= PendingFallLimit)
            {
                if (_fallTrace++ < 20)
                    AuthorityLine($"{LegacyPrefix}capture fall: the list of {PendingFallLimit} records is full; role {role} " +
                        "waits for the event 33 before its next event 29.");
                continue;
            }
            _fallRole[_fallCount] = role;
            _fallDue[_fallCount] = now + CaptureFallClear;
            _fallCount++;
        }
    }

    /// <summary>Event 33 for every fallen record whose time came and whose role the field has not given out again.</summary>
    private void ClearCaptureFalls(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_seatFalls.Count > 0)
            ClearSeatFalls(now, outbound);
        if (_fallCount == 0)
            return;
        List<ushort>? due = null;
        var kept = 0;
        for (var index = 0; index < _fallCount; index++)
        {
            if (_fallDue[index] > now)
            {
                _fallRole[kept] = _fallRole[index];
                _fallDue[kept] = _fallDue[index];
                kept++;
                continue;
            }
            if (_npcs.ObjectOf(_fallRole[index]) is null)
                (due ??= []).Add(_fallRole[index]);
        }
        _fallCount = kept;
        if (due is null)
            return;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, [.. ArenaNpcField.PackedRetires(seat.Sequence, ViewOf(seat.Participant).Retire(due))]);
    }

    /// <summary>Under the views each seat's client holds its own records.</summary>
    private void NoteSeatFalls(IReadOnlyList<ushort> retired, DateTimeOffset now)
    {
        foreach (var seat in PopulatedSeats(-1))
        {
            var waiting = _seatFalls.Count(item => item.Seat == seat.Participant);
            foreach (var id in retired)
            {
                if (!SeatShows(seat.Participant, id, out var local))
                    continue;
                if (waiting >= PendingFallLimit)
                {
                    if (_fallTrace++ < 20)
                        AuthorityLine($"{LegacyPrefix}capture fall: p{seat.Participant}'s list of {PendingFallLimit} records is full; " +
                            $"id {id} waits for the event 33 before its next event 29.");
                    continue;
                }
                _seatFalls.Add((seat.Participant, id, local, _npcs.ObjectOf(id), now + CaptureFallClear));
                waiting++;
            }
        }
    }

    private void ClearSeatFalls(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var due = new List<ushort>[ArenaBattleCodec.RoleCount];
        var kept = 0;
        for (var index = 0; index < _seatFalls.Count; index++)
        {
            var item = _seatFalls[index];
            if (item.Due > now)
            {
                _seatFalls[kept++] = item;
                continue;
            }
            if (_npcs.ObjectOf(item.Id) == item.Object && ViewOf(item.Seat).TryLocal(item.Id, out var local) && local == item.Local)
                (due[item.Seat] ??= []).Add(item.Id);
        }
        _seatFalls.RemoveRange(kept, _seatFalls.Count - kept);
        foreach (var seat in PopulatedSeats(-1))
            if (due[seat.Participant] is { } ids)
                Queue(outbound, seat.Participant, [.. ArenaNpcField.PackedRetires(seat.Sequence, ViewOf(seat.Participant).Retire(ids))]);
    }

    /// <summary>The records still waiting for their event 33.</summary>
    internal int PendingCaptureFalls { get { lock (_gate) return _fallCount; } }
}
