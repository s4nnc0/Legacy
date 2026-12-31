using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// <see cref="OwnerEventsTestingRule.Bound"/>: events 30 and 31 of an NPC role and the relays of its event 36 only to a client that holds
/// the role.
/// </summary>
public sealed partial class ArenaMatch
{
    private static OwnerEventsTestingRule _ownerEventsRule = OwnerEventsTestingRule.All;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseOwnerEventsRule(OwnerEventsTestingRule rule) =>
        _ownerEventsRule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "ownerEvents");

    public static OwnerEventsTestingRule OwnerEventsRule => _ownerEventsRule;

    public static string OwnerEventsStartLine(OwnerEventsTestingRule rule) => $"Owner events: {rule} (" + (rule == OwnerEventsTestingRule.Bound
        ? "events 30 and 31 of an NPC role, and the relays of its event 36, go only to a seat whose client got the role's event 29 " +
          "since its bind (a lieutenant's role while it has seen the lieutenant); an heir is such a seat; a role no populated seat " +
          "holds loses its owner without an event"
        : "events 30 and 31 of an NPC role go to every seat the path names, also one that populated after the role's member fell, " +
          "whose client then takes AI record 0x80") + ").";

    /// <summary>At most this many lines of the rule a match, queued under the match lock and written after it.</summary>
    public const int OwnerEventsLines = 60;

    private readonly OwnerEventsTestingRule _ownerEvents = _ownerEventsRule;

    private bool OwnerEventsBound => _ownerEvents == OwnerEventsTestingRule.Bound;

    /// <summary>The client's role records: the table is by the viewer's role.</summary>
    private const int BoundRecords = 128;

    /// <summary>[viewer × 128 + the viewer's role]: an event 29 naming the role went to the viewer's client since its bind.</summary>
    private readonly bool[] _npcBound = new bool[ArenaBattleCodec.RoleCount * BoundRecords];

    private int _ownerEventsForgotten;
    private int _ownerEventsWithheld;
    private int _ownerEventsFacings;
    private int _ownerEventsLines;

    /// <summary>
    /// The viewer's client holds the NPC id's role (the viewer's view names it): an event 29 named it since the bind, or it has seen the
    /// lieutenant.
    /// </summary>
    private bool NpcBound(int viewer, ushort id) =>
        viewer is >= 0 and < ArenaBattleCodec.RoleCount && ViewOf(viewer).TryLocal(id, out var role) && role < BoundRecords &&
        (_npcBound[viewer * BoundRecords + role] || role >= FirstLieutenantRole && SeenBy(viewer, role - FirstLieutenantRole)) &&
        HeldBy(viewer, id);

    /// <summary>
    /// The event 29 of these groups goes to the viewer's client, as the viewer's view renders them: it holds every member the event names.
    /// </summary>
    private void BindGroups(int viewer, IEnumerable<ArenaNpcGroup> groups)
    {
        var view = ViewOf(viewer);
        foreach (var group in groups)
            if (view.Render(group) is { } shown)
                BindGroup(viewer, shown);
    }

    /// <summary>The event 29 of a group as the viewer's view rendered it: its roles are the viewer's.</summary>
    private void BindGroup(int viewer, CampaignNpcGroup shown)
    {
        if (viewer is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        foreach (var role in shown.SubordinateRoles.Append(shown.LeaderRole))
            if (role < BoundRecords)
                _npcBound[viewer * BoundRecords + role] = true;
    }

    /// <summary>The first groups of a battle, streamed at a population: every other populated seat gets their event 29.</summary>
    private void BindOthers(int participant, IReadOnlyList<ArenaNpcGroup> groups)
    {
        foreach (var other in PopulatedSeats(participant))
            BindGroups(other.Participant, groups);
    }

    /// <summary>A seat bound again (02:06): its client starts from the battle's reset and holds no NPC role.</summary>
    private void ForgetBound(int viewer)
    {
        if (viewer is >= 0 and < ArenaBattleCodec.RoleCount)
            Array.Clear(_npcBound, viewer * BoundRecords, BoundRecords);
    }

    /// <summary><see cref="ReassignOwnedBy"/> under bound: the kept roles (their keeper owns them, so it holds them).</summary>
    private void ReassignOwnedByBound(int leaving, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        var kept = new Dictionary<int, List<ushort>>();
        for (var index = 0; index < _transferTo.Length; index++)
        {
            var role = (ushort)index;
            if (_transferTo[role] != leaving) continue;
            _transferTo[role] = NoOwner;
            _handoverAt[role] = default;
            _handoverSends[role] = 0;
            var keeper = _npcOwner[role];
            if (keeper < 0 || keeper == leaving || _seats[keeper] is not { Populated: true, Connected: true }) continue;
            _ownerSince[role] = now;
            if (!kept.TryGetValue(keeper, out var list)) kept[keeper] = list = [];
            list.Add(role);
        }
        foreach (var (keeper, list) in kept)
            foreach (var chunk in ViewOf(keeper).Locals(list).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var role in chunk) ArenaBattleCodec.Authorize(events, role);
                Queue(outbound, keeper, ArenaBattleCodec.Activate(events));
            }
        for (var role = 0; role < _npcOwner.Length; role++)
            if (_npcOwner[role] == leaving) _transferTo[role] = NoOwner;
        var roles = Enumerable.Range(0, _npcOwner.Length).Where(role => _npcOwner[role] == leaving).Select(role => (ushort)role).ToList();
        if (roles.Count == 0) return;
        var seats = PopulatedSeats(leaving).Select(seat => seat.Participant).ToList();
        if (seats.Count == 0)
        {
            ForgetOwners(roles);
            return;
        }
        var order = seats.OrderBy(HeirRank)
            .ThenBy(participant => Square(_positions[participant], _positions[leaving].X, _positions[leaving].Z))
            .ThenBy(participant => participant).ToList();
        var nearest = order[0];
        var heirs = new Dictionary<ushort, int>();
        foreach (var group in _npcs.Present())
        {
            if (!RolesOf(group).Any(role => _npcOwner[role] == leaving)) continue;
            var preferred = BrokerLive ? ChooseOwner(group, leaving, now) : PreferredOwner(group, NoOwner, now, out _);
            var heir = preferred >= 0 && preferred != leaving ? preferred : nearest;
            foreach (var role in RolesOf(group))
                if (_npcOwner[role] == leaving) heirs[role] = heir;
        }
        var moved = new List<ushort>();
        var forgotten = new List<ushort>();
        foreach (var role in roles)
        {
            var heir = heirs.TryGetValue(role, out var chosen) ? chosen : nearest;
            if (!NpcBound(heir, role))
                heir = order.FirstOrDefault(participant => NpcBound(participant, role), NoOwner);
            if (heir < 0)
            {
                forgotten.Add(role);
                continue;
            }
            _npcOwner[role] = heir;
            _ownerSince[role] = now;
            moved.Add(role);
        }
        ForgetOwners(forgotten);
        Dictionary<int, int>? withheld = null;
        foreach (var seat in PopulatedSeats(leaving))
        {
            var packets = new List<byte[]>();
            var authorized = false;
            var view = ViewOf(seat.Participant);
            var events = new ArenaBattleCodec.Events();
            foreach (var role in moved)
            {
                if (!view.TryLocal(role, out var local))
                {
                    Withheld(ref withheld, seat.Participant);
                    continue;
                }
                if (_npcOwner[role] == seat.Participant)
                {
                    ArenaBattleCodec.Authorize(events, local);
                    authorized = true;
                }
                else if (NpcBound(seat.Participant, role))
                    ArenaBattleCodec.Handover(events, (byte)_npcOwner[role], local);
                else
                {
                    Withheld(ref withheld, seat.Participant);
                    continue;
                }
                if (events.Count < HandoversPerPacket) continue;
                packets.Add(events.Build(seat.Sequence));
                events = new ArenaBattleCodec.Events();
            }
            if (events.Count > 0)
                packets.Add(events.Build(seat.Sequence));
            if (authorized)
                packets.Add(ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(seat.Sequence));
            if (packets.Count > 0)
                Queue(outbound, seat.Participant, packets);
        }
        if (moved.Count > 0 && OwnerLogAllowed(now))
            AuthorityLine($"p{leaving} left; its {moved.Count} NPC role(s) go to " +
                $"{string.Join(", ", moved.Select(role => _npcOwner[role]).Distinct().Select(heir => $"p{heir}"))}.");
        NoteOwnerEvents($"p{leaving} left", forgotten, withheld);
    }

    private void ReleasedBound(int participant, ushort role, Dictionary<int, ArenaBattleCodec.Events> relays, HashSet<int> authorized,
        DateTimeOffset now)
    {
        var wanted = role < _transferTo.Length ? _transferTo[role] : NoOwner;
        if (!ArenaNpcField.IsNpcRole(role) || _npcOwner[role] != participant || wanted < 0)
            return;
        _releasedInReport[role] = true;
        _anyReleasedInReport = true;
        var heir = _seats[wanted] is { Populated: true, Connected: true } && NpcBound(wanted, role) && !Silent(wanted, now) ? wanted : HolderFallback(role, -1);
        if (ViewsOn) heir = HeldHeir(role, ExitOf(role) ? participant : -1, heir, bound: true);
        _transferTo[role] = NoOwner;
        _handoverAt[role] = default;
        _handoverSends[role] = 0;
        if (heir < 0)
        {
            ForgetOwners([role]);
            NoteOwnerEvents($"p{participant} let role {role} go (C2S 7)", [role], null);
            return;
        }
        _npcOwner[role] = heir;
        _ownerSince[role] = now;
        if (ViewOf(heir).TryLocal(role, out var granted))
            ArenaBattleCodec.Authorize(RelayTo(relays, heir), granted);
        authorized.Add(heir);
        Dictionary<int, int>? withheld = null;
        foreach (var other in PopulatedSeats(heir))
            if (other.Participant != participant)
            {
                if (!NpcBound(other.Participant, role) || !ViewOf(other.Participant).TryLocal(role, out var local))
                {
                    Withheld(ref withheld, other.Participant);
                    continue;
                }
                ArenaBattleCodec.Handover(RelayTo(relays, other.Participant), (byte)heir, local);
                NoteProbe(other.Participant, role, now);
            }
        NoteOwnerEvents($"role {role} goes from p{participant} to p{heir} (C2S 7)", [], withheld);
    }

    private int CompleteHandoverBound(ushort role, int heir, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound, bool activate)
    {
        var old = _npcOwner[role];
        _transferTo[role] = NoOwner;
        _handoverAt[role] = default;
        _handoverSends[role] = 0;
        if (heir is < 0 or >= ArenaBattleCodec.RoleCount || _seats[heir] is not { Populated: true, Connected: true } || !NpcBound(heir, role) || Silent(heir, now))
        {
            heir = HolderFallback(role, -1);
            if (heir < 0)
            {
                ForgetOwners([role]);
                NoteOwnerEvents($"the handover of role {role} ends without an answer", [role], null);
                return NoOwner;
            }
        }
        _npcOwner[role] = heir;
        _ownerSince[role] = now;
        var authorize = new ArenaBattleCodec.Events();
        if (ViewOf(heir).TryLocal(role, out var granted))
            ArenaBattleCodec.Authorize(authorize, granted);
        Queue(outbound, heir, activate ? ArenaBattleCodec.Activate(authorize) : authorize);
        Dictionary<int, int>? withheld = null;
        foreach (var seat in PopulatedSeats(heir))
            if (seat.Participant != old)
            {
                if (!NpcBound(seat.Participant, role) || !ViewOf(seat.Participant).TryLocal(role, out var local))
                {
                    Withheld(ref withheld, seat.Participant);
                    continue;
                }
                Queue(outbound, seat.Participant, ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)heir, local));
                NoteProbe(seat.Participant, role, now);
            }
        NoteOwnerEvents($"role {role} taken over by p{heir} without an answer", [], withheld);
        return heir;
    }

    /// <summary>
    /// <see cref="FallbackOwner"/> among the seats that hold the role: its choice when that seat holds it, else the living, then nearest
    /// seat to the role's last place that does; NoOwner when none does.
    /// </summary>
    private int HolderFallback(ushort role, int excluded)
    {
        var chosen = FallbackOwner(role, excluded);
        if (chosen < 0 || NpcBound(chosen, role))
            return chosen;
        var place = _npcPlaced[role] ? (_npcPlaces[role].X / 50, _npcPlaces[role].Z / 50) : (0, 0);
        var best = NoOwner;
        var bestKey = (1, long.MaxValue);
        foreach (var seat in PopulatedSeats(excluded))
        {
            if (!NpcBound(seat.Participant, role))
                continue;
            var key = (HeirRank(seat.Participant), Square(_positions[seat.Participant], place.Item1, place.Item2));
            if (best < 0 || key.CompareTo(bestKey) < 0) (best, bestKey) = (seat.Participant, key);
        }
        return best;
    }

    /// <summary>
    /// A refused handover sent again under bound: not to a seat that does not hold the role (its client never got its event 29).
    /// </summary>
    private void RetryWithheld(int participant, ushort role)
    {
        if (_seats[participant] is not { Populated: true, Connected: true })
            return;
        Dictionary<int, int>? withheld = null;
        Withheld(ref withheld, participant);
        NoteOwnerEvents($"the refused handover of role {role} is not sent again", [], withheld);
    }

    /// <summary>The owner's C2S 15 or 46 of an NPC role as event 36, only to the other seats that hold the role.</summary>
    private void RelayBoundFacing(int participant, ushort role, ReadOnlySpan<byte> payload, int bodyOffset,
        Dictionary<int, ArenaBattleCodec.Events> relays)
    {
        foreach (var other in SeatsExcept(participant))
        {
            if (!NpcBound(other.Participant, role) || !TryRelayRole(other.Participant, participant, role, false, out var local))
            {
                _ownerEventsFacings++;
                continue;
            }
            ArenaBattleCodec.RelayFacing(RelayTo(relays, other.Participant), local, payload, bodyOffset);
        }
    }

    private static void Withheld(ref Dictionary<int, int>? withheld, int participant)
    {
        withheld ??= [];
        withheld[participant] = withheld.GetValueOrDefault(participant) + 1;
    }

    /// <summary>Counts what the rule changed and queues one line for it (at most <see cref="OwnerEventsLines"/> a match).</summary>
    private void NoteOwnerEvents(string what, IReadOnlyCollection<ushort> forgotten, Dictionary<int, int>? withheld)
    {
        _ownerEventsForgotten += forgotten.Count;
        if (withheld is not null)
            foreach (var count in withheld.Values)
                _ownerEventsWithheld += count;
        if (forgotten.Count == 0 && withheld is null || _ownerEventsLines >= OwnerEventsLines)
            return;
        _ownerEventsLines++;
        var parts = new List<string>();
        if (forgotten.Count > 0)
            parts.Add($"role(s) [{string.Join(", ", forgotten)}] held by no populated seat lose their owner without event 30/31");
        if (withheld is not null)
            parts.Add("event(s) 30/31 not sent to a seat without the role's event 29: " +
                string.Join(", ", withheld.OrderBy(item => item.Key).Select(item => $"p{item.Key} x{item.Value}")));
        AuthorityLine($"owner events bound: {what}: {string.Join("; ", parts)}.");
    }
}
