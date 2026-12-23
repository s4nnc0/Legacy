using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The roles on the wire and the world's NPC ids.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>A line for each of the first reports a match leaves out under the seats' own views.</summary>
    private const int InboundDropLines = 20;

    /// <summary>
    /// The role fields (bit offsets in the event's body, 7 bits each) of every C2S event the server reads a role from; the emitters look
    /// the role up among the records in use.
    /// </summary>
    internal static readonly (byte Id, int[] Fields)[] ReportRoleFields =
    [
        (7, [0]), (8, [0]), (9, [0]), (10, [0]), (11, [0]), (12, [0]), (13, [0, 7]), (14, [64, 71]), (15, [0]), (16, [0]),
        (17, [0]), (18, [0]), (19, [0]), (25, [0]), (30, [0]), (44, [8, 15]), (46, [0, 31]),
    ];

    private static readonly int[]?[] RoleFieldsById = RoleFieldTable();

    /// <summary>The seats' own views (testing.npcViews permuted or shifted), or null: every seat uses the shared numbering.</summary>
    private readonly SeatView[]? _views;

    private long _inboundDropped;
    private int _inboundDropLines;

    /// <summary>The reports' events left out under the seats' own views (a role the reporter's client does not hold).</summary>
    internal long InboundDropped => Interlocked.Read(ref _inboundDropped);

    private static int[]?[] RoleFieldTable()
    {
        var table = new int[]?[ClientWorldEventCodec.SupportedEventBodyBitLengths.Length];
        foreach (var (id, fields) in ReportRoleFields)
            table[id] = fields;
        return table;
    }

    /// <summary>The seats' own views of the match.</summary>
    private SeatView[]? SeatViews(Func<DateTimeOffset> clock) =>
        ViewsPhase is NpcViewsPhase.Permuted or NpcViewsPhase.Shifted
            ? [.. Enumerable.Range(0, ArenaBattleCodec.RoleCount).Select(seat => SeatView.Permuted(seat, clock))]
            : ViewsPhase == NpcViewsPhase.Wide
            ? [.. Enumerable.Range(0, ArenaBattleCodec.RoleCount).Select(seat => SeatView.Wide(seat, clock))]
            : null;

    /// <summary>The seat's names for the world's NPC ids.</summary>
    private SeatView ViewOf(int participant) => _views is null ? SeatView.Shared : _views[participant];

    /// <summary>
    /// Under the seats' own views, a report without the events that name an NPC role its client does not hold: their bits are taken out, so
    /// no handler applies them.
    /// </summary>
    private byte[]? HeldReport(int participant, ReadOnlySpan<byte> payload, List<ArenaBattleCodec.ClientEvent> events, DateTimeOffset now)
    {
        if (_views is null)
            return null;
        var view = _views[participant];
        List<int>? left = null;
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            if (RoleFieldsById[item.Id] is not { } fields)
                continue;
            foreach (var field in fields)
            {
                var role = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + field, 7);
                if (view.Holds(role, now))
                    continue;
                (left ??= []).Add(index);
                Interlocked.Increment(ref _inboundDropped);
                if (_inboundDropLines++ < InboundDropLines)
                    FieldLog($"role ids: p{participant}'s C2S {item.Id} names role {role}, which its client does not hold " +
                        $"(no S2C 29 named it, or its S2C 33 is {ArenaNpcField.RoleQuarantine.TotalSeconds:0} s old or more); the event is not applied");
                break;
            }
        }
        if (left is null)
            return null;
        var bits = 6;
        for (var index = 0; index < events.Count; index++)
            if (!left.Contains(index))
                bits += 6 + events[index].BodyLength;
        var kept = new byte[(bits + 7) / 8];
        var cursor = 0;
        for (var index = 0; index < events.Count; index++)
        {
            if (left.Contains(index))
                continue;
            var item = events[index];
            for (var bit = item.BodyOffset - 6; bit < item.BodyOffset + item.BodyLength; bit++, cursor++)
                if (ArenaBattleCodec.ReadBits(payload, bit, 1) != 0)
                    kept[cursor >> 3] |= (byte)(1 << (cursor & 7));
        }
        return kept;
    }

    /// <summary>The world id of a role field a seat's client reported (its 7 bits as read).</summary>
    private ushort RoleIn(int reporter, uint wire) => ViewOf(reporter).Global((byte)wire);

    /// <summary>
    /// The participant a participant role of a seat's report stands for (<see cref="ArenaBattleCodec.ParticipantOf"/>; the roles 0..7 are
    /// the same in the world).
    /// </summary>
    private static int ParticipantOfId(int reporter, ushort role) => ArenaBattleCodec.ParticipantOf(reporter, (byte)(role % ArenaBattleCodec.RoleCount));

    /// <summary>The world id of a role a seat's client reported, decoded already (an observation's role field).</summary>
    private ushort RoleIn(int reporter, byte wire) => ViewOf(reporter).Global(wire);

    /// <summary>
    /// A reported hit (C2S 13/14/44) with both roles read into world ids; the wire roles stay for the participants (the reporter's
    /// projection).
    /// </summary>
    private readonly record struct WorldHit(byte EventId, ushort AttackerId, ushort TargetId, byte AttackerWire, byte TargetWire);

    /// <summary>The world ids of a reported hit's roles.</summary>
    private WorldHit HitIn(int reporter, ClientCombatEvent combat) =>
        new(combat.EventId, RoleIn(reporter, combat.AttackerRole), RoleIn(reporter, combat.TargetRole), combat.AttackerRole, combat.TargetRole);

    /// <summary>The world's groups as the seat's events 29 name them (the groups it holds no role for left out).</summary>
    private List<CampaignNpcGroup> Rendered(int participant, IEnumerable<ArenaNpcGroup> groups)
    {
        var view = ViewOf(participant);
        var shown = new List<CampaignNpcGroup>();
        foreach (var group in groups)
            if (view.Render(group) is { } rendered)
                shown.Add(rendered);
        return shown;
    }

    /// <summary>
    /// Event 37 (role 7, Life 11) of NPC ids to every populated seat, each seat naming them by its view, in packets of
    /// <see cref="LifeEventsPerPacket"/> events (the heals of a step, in id order).
    /// </summary>
    private void QueueNpcLives(IReadOnlyList<(ushort Id, ushort Shown)> lives, Dictionary<long, List<byte[]>> outbound)
    {
        if (lives.Count == 0)
            return;
        foreach (var seat in PopulatedSeats(-1))
        {
            var view = ViewOf(seat.Participant);
            ArenaBattleCodec.Events? events = null;
            foreach (var (id, shown) in lives)
            {
                if (!view.TryLocal(id, out var role))
                    continue;
                ArenaBattleCodec.Health(events ??= new ArenaBattleCodec.Events(), role, shown);
                if (events.Count < LifeEventsPerPacket)
                    continue;
                Queue(outbound, seat.Participant, events);
                events = null;
            }
            if (events is not null)
                Queue(outbound, seat.Participant, events);
        }
    }

    /// <summary>
    /// The role a viewer's client gives a role another seat reported: the reporter's own player (role 0) by the viewer's projection, an NPC
    /// by the viewer's view.
    /// </summary>
    private bool TryRelayRole(int viewer, int reporter, ushort id, bool own, out byte role)
    {
        if (own)
        {
            role = ArenaBattleCodec.RoleOf(viewer, reporter);
            return true;
        }
        return ViewOf(viewer).TryLocal(id, out role);
    }
}
