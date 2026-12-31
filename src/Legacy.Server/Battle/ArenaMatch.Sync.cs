using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>How the clients of one battle stay in step.</summary>
public sealed partial class ArenaMatch
{
    public const int NoOwner = -1;
    public static readonly TimeSpan HandoverRetry = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan TrafficLogInterval = TimeSpan.FromSeconds(30);

    /// <summary>Events per class-65 packet of a handover burst (19 bits each).</summary>
    private const int HandoversPerPacket = 40;

    private readonly int[] _npcOwner = Enumerable.Repeat(NoOwner, NpcIds.Capacity).ToArray();
    private readonly int[] _transferTo = Enumerable.Repeat(NoOwner, NpcIds.Capacity).ToArray();
    private DateTimeOffset _nextOwnershipCheck;

    /// <summary>How often the owners of the present groups are looked at again.</summary>
    public static readonly TimeSpan OwnershipCheckInterval = TimeSpan.FromSeconds(1);
    private readonly Dictionary<(int Participant, ushort Role), DateTimeOffset> _handoverRetries = [];
    private readonly long[,] _traffic = new long[ArenaBattleCodec.RoleCount, 64];
    private readonly (uint Frame, uint Time)?[] _counters = new (uint Frame, uint Time)?[ArenaBattleCodec.RoleCount];
    private DateTimeOffset _nextTrafficLog;

    public int NpcOwnerOf(ushort role) { lock (_gate) return role < _npcOwner.Length ? _npcOwner[role] : NoOwner; }

    private static IEnumerable<ushort> RolesOf(ArenaNpcGroup group) => group.SubordinateRoles.Append(group.LeaderRole);

    private static long Square((int X, int Z) place, int x, int z) =>
        (long)(place.X - x) * (place.X - x) + (long)(place.Z - z) * (place.Z - z);

    /// <summary>The present player nearest to each group owns its roles.</summary>
    private void AssignOwners(IEnumerable<ArenaNpcGroup> groups)
    {
        var seats = PopulatedSeats(-1).Select(seat => seat.Participant).ToList();
        if (seats.Count == 0) return;
        var now = _clock();
        foreach (var group in groups)
        {
            // A group spawned again (a returned formation, a rebuilt garrison) keeps its object id but starts afresh.
            _groupAuthority.Remove(group.Object.ObjectId);
            foreach (var role in RolesOf(group))
            {
                ResetEngagement(role, now);
                if (BurnOn) ForgetBurn(role, now);
                _npcPlaced[role] = false;
                _transferTo[role] = NoOwner;
            }
            var preferred = BrokerLive ? ChooseOwner(group, NoOwner, now) : PreferredOwner(group, NoOwner, now, out _);
            var holders = HolderMask(group);
            // Under wide only the seats whose views take the group get its S2C 29; none: no owner.
            var owner = preferred >= 0 ? preferred : seats.Where(participant => Holds(holders, participant))
                .OrderBy(participant => Square(_positions[participant], group.Object.X, group.Object.Z))
                .ThenBy(participant => participant).FirstOrDefault(NoOwner);
            foreach (var role in RolesOf(group))
            {
                _npcOwner[role] = owner;
                // A reused role starts without the last place its previous occupant reported and without a handover left pending by it.
                _npcPlaced[role] = false;
                _transferTo[role] = NoOwner;
                _stuckSince[role] = default;
            }
        }
    }

    private void ForgetOwners(IEnumerable<ushort> roles)
    {
        foreach (var role in roles)
            if (role < _npcOwner.Length) (_npcOwner[role], _transferTo[role]) = (NoOwner, NoOwner);
    }

    /// <summary>Event 30 for every role of the groups that the seat does not own, in packets of 40.</summary>
    private List<byte[]> Handovers(int participant, int sequence, IEnumerable<ArenaNpcGroup> groups)
    {
        var packets = new List<byte[]>();
        var events = new ArenaBattleCodec.Events();
        var now = _clock();
        var view = ViewOf(participant);
        foreach (var role in groups.SelectMany(RolesOf))
        {
            var owner = _npcOwner[role];
            if (owner < 0 || owner == participant || !view.TryLocal(role, out var local))
                continue;
            ArenaBattleCodec.Handover(events, (byte)owner, local);
            NoteProbe(participant, role, now);
            if (events.Count < HandoversPerPacket) continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0) packets.Add(events.Build(sequence));
        return packets;
    }

    /// <summary>
    /// A player entering takes the present groups nearer to it than to their owner: it owns them already by their event 29, and the old
    /// owner gets event 30.
    /// </summary>
    private void ClaimNearGroups(int participant, IEnumerable<ArenaNpcGroup> groups, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        var claimed = new List<ushort>();
        foreach (var group in groups)
        {
            // Under wide the seat arriving gets the event 29 of the groups its view takes only.
            if (!Holds(HolderMask(group), participant)) continue;
            // A group spawned while no seat was in the battle has no owner; the seat arriving owns it by its event 29.
            if (_npcOwner[group.LeaderRole] < 0)
            {
                foreach (var role in RolesOf(group))
                {
                    _npcOwner[role] = participant;
                    _ownerSince[role] = now;
                    _npcPlaced[role] = false;
                    _transferTo[role] = NoOwner;
                }
                continue;
            }
            var owner = _npcOwner[group.LeaderRole];
            if (owner < 0 || owner == participant || RolesOf(group).Any(role => _transferTo[role] >= 0))
                continue;
            if (BrokerLive ? !ClaimsOnArrival(participant, owner, group, now) :
                Square(_positions[participant], group.Object.X, group.Object.Z) >= Square(_positions[owner], group.Object.X, group.Object.Z) ||
                PreferredOwner(group, NoOwner, now, out _) is >= 0 and var preferred && preferred != participant)
                continue;
            foreach (var role in RolesOf(group))
            {
                _npcOwner[role] = participant;
                _ownerSince[role] = now;
                claimed.Add(role);
            }
        }
        if (claimed.Count == 0) return;
        // The claimer owns them from its own event 29; every other seat, the old owner and the seats populated before, records the claimer
        // as the role's owner participant.
        foreach (var seat in PopulatedSeats(participant))
        {
            var packets = new List<byte[]>();
            IEnumerable<ushort> told = ViewsOn ? claimed.Where(role => HeldBy(seat.Participant, role)) : claimed;
            foreach (var chunk in ViewOf(seat.Participant).Locals(told).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var role in chunk)
                    ArenaBattleCodec.Handover(events, (byte)participant, role);
                packets.Add(events.Build(seat.Sequence));
            }
            Queue(outbound, seat.Participant, packets);
        }
    }

    /// <summary>The roles of a player that left go to the present player nearest to it.</summary>
    private void ReassignOwnedBy(int leaving, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        if (OwnerEventsBound) { ReassignOwnedByBound(leaving, outbound); return; }
        // A role the leaver was about to take: its keeper may already have let it go, so it takes it back (event 31, 43); the other seats
        // were never told of the move.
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
        // Each group goes to the enemy that can fight it, else to the living player nearest to the leaver.
        var nearest = seats.OrderBy(HeirRank)
            .ThenBy(participant => Square(_positions[participant], _positions[leaving].X, _positions[leaving].Z))
            .ThenBy(participant => participant).First();
        var heirs = new Dictionary<ushort, int>();
        foreach (var group in _npcs.Present())
        {
            if (!RolesOf(group).Any(role => _npcOwner[role] == leaving)) continue;
            var preferred = BrokerLive ? ChooseOwner(group, leaving, now) : PreferredOwner(group, NoOwner, now, out _);
            var heir = preferred >= 0 && preferred != leaving ? preferred : nearest;
            if (ViewsOn) heir = HolderHeir(group, leaving, heir);
            foreach (var role in RolesOf(group))
                if (_npcOwner[role] == leaving) heirs[role] = heir;
        }
        foreach (var role in roles)
        {
            var heir = heirs.TryGetValue(role, out var chosen) ? chosen : nearest;
            _npcOwner[role] = heir;
            _ownerSince[role] = now;
        }
        foreach (var seat in PopulatedSeats(leaving))
        {
            var packets = new List<byte[]>();
            var authorized = false;
            var view = ViewOf(seat.Participant);
            foreach (var chunk in roles.Where(role => _npcOwner[role] >= 0 && HeldBy(seat.Participant, role) && view.TryLocal(role, out _)).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var role in chunk)
                {
                    view.TryLocal(role, out var local);
                    if (_npcOwner[role] == seat.Participant)
                    {
                        ArenaBattleCodec.Authorize(events, local);
                        authorized = true;
                    }
                    else ArenaBattleCodec.Handover(events, (byte)_npcOwner[role], local);
                }
                packets.Add(events.Build(seat.Sequence));
            }
            if (authorized)
                packets.Add(ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(seat.Sequence));
            Queue(outbound, seat.Participant, packets);
        }
        if (OwnerLogAllowed(now))
            ConsoleLog.Info($"Arena match {Id}: p{leaving} left; its {roles.Count} NPC role(s) go to " +
                $"{string.Join(", ", roles.Select(role => _npcOwner[role]).Distinct().Select(heir => $"p{heir}"))}.");
    }

    /// <summary>A group follows the player fighting it.</summary>
    private void MoveOwners(Dictionary<long, List<byte[]>> outbound)
    {
        var living = PopulatedSeats(-1).Where(seat => !_down[seat.Participant]).Select(seat => seat.Participant).ToList();
        if (living.Count == 0) return;
        var now = _clock();
        var moves = new List<(ushort Role, int Owner, int Heir)>();
        var reasons = new List<string>();
        foreach (var group in _npcs.Present())
        {
            var owner = _npcOwner[group.LeaderRole];
            if (owner < 0)
            {
                AdoptOrphan(group, living, now, outbound);
                continue;
            }
            if (RolesOf(group).Any(role => _transferTo[role] >= 0)) continue;
            var heir = LegacyHeir(group, owner, living, now, out var reason);
            if (heir < 0 || heir == owner) continue;
            reasons.Add($"group {group.Object.ObjectId} p{owner}->p{heir} ({reason})");
            foreach (var role in RolesOf(group))
            {
                if (_npcOwner[role] != owner) continue;
                ClearExit(role);
                _transferTo[role] = heir;
                _handoverAt[role] = now;
                _handoverSends[role] = 1;
                moves.Add((role, owner, heir));
            }
        }
        if (moves.Count == 0) return;
        // The old owner lets go first (event 30 → C2S 7).
        foreach (var seat in PopulatedSeats(-1))
        {
            var packets = new List<byte[]>();
            var view = ViewOf(seat.Participant);
            foreach (var chunk in moves.Where(item => item.Owner == seat.Participant && view.TryLocal(item.Role, out _)).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var (role, _, heir) in chunk)
                    if (view.TryLocal(role, out var local))
                        ArenaBattleCodec.Handover(events, (byte)heir, local);
                packets.Add(events.Build(seat.Sequence));
            }
            if (packets.Count > 0) Queue(outbound, seat.Participant, packets);
        }
        if (OwnerLogAllowed(now))
            ConsoleLog.Info($"Arena match {Id}: {moves.Count} NPC role(s) change owner [{string.Join("; ", reasons.Take(8))}" +
                (reasons.Count > 8 ? $"; {reasons.Count - 8} more" : "") + "].");
    }

    private int LegacyHeir(ArenaNpcGroup group, int owner, IReadOnlyList<int> living, DateTimeOffset now, out string reason)
    {
        var heir = PreferredOwner(group, owner, now, out reason);
        var holders = HolderMask(group);
        IReadOnlyList<int> candidates = ViewsOn ? living.Where(participant => Holds(holders, participant)).ToList() : living;
        if (heir >= 0 || candidates.Count == 0) return heir;
        // Nobody the group can fight: the distance rule.
        var leader = group.LeaderRole;
        var (x, z) = _npcPlaced[leader] ? (_npcPlaces[leader].X / 50, _npcPlaces[leader].Z / 50) : (group.Object.X, group.Object.Z);
        var nearest = candidates.OrderBy(participant => Square(_positions[participant], x, z)).First();
        if (nearest == owner) return NoOwner;
        var ownerAway = _seats[owner] is not { Populated: true, Connected: true } || !Holds(holders, owner);
        var toNearest = Square(_positions[nearest], x, z);
        var toOwner = Square(_positions[owner], x, z);
        if (!ownerAway && (toOwner * 4 <= toNearest * 9 || toOwner <= 30 * 30)) return NoOwner;
        reason = "nearer";
        return nearest;
    }

    private bool ClaimsOnArrival(int participant, int owner, ArenaNpcGroup group, DateTimeOffset now)
    {
        if (_npcs.SourceOfRole(group.LeaderRole) is not { } source || _down[participant])
            return false;
        var ai = AiOf(source);
        var enemy = IsEnemyCandidate(participant, source.Team);
        if (IsEnemyCandidate(owner, source.Team) && AuthorityTier(owner, group, source, ai, keeping: true, now) is var ownerTier &&
            (ownerTier <= 2 || ownerTier == 3 && (ai == GroupAi.Other || !enemy ||
                AuthorityTier(participant, group, source, ai, keeping: false, now) != 2)))
            return false;
        if (enemy && AuthorityTier(participant, group, source, ai, keeping: false, now) is 2 or 3)
            return true;
        var ownerDistance = GroupDistance(owner, group);
        var distance = GroupDistance(participant, group);
        if (ownerDistance < (long)EnemyWatch * EnemyWatch || distance > (long)CustodyNear * CustodyNear || distance * 4 > ownerDistance)
            return false;
        if (enemy) return true;
        var holders = HolderMask(group);
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
            if (p != participant && IsEnemyCandidate(p, source.Team) && Holds(holders, p) && GroupDistance(p, group) <= (long)EnemyWatch * EnemyWatch)
                return false;
        return true;
    }

    /// <summary>The owner-driven relays of one report.</summary>
    private void SyncReport(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        var authorized = new HashSet<int>();
        foreach (var item in events)
        {
            if (item.Id < 64) _traffic[participant, item.Id]++;
            NoteRareEvent(participant, item.Id, now);
            if (RelayFillIn(participant, payload, item, relays, now)) continue;
            switch (item.Id)
            {
                case 10 or 11 or 12:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    if (!ArenaNpcField.IsNpcRole(role) || _npcOwner[role] != participant) break;
                    NoteRelayed(role, now);
                    foreach (var other in SeatsExcept(participant))
                        if (ViewOf(other.Participant).TryLocal(role, out var local))
                            ArenaBattleCodec.Relay(RelayTo(relays, other.Participant), item.Id, local, payload, item.BodyOffset);
                    break;
                }
                case 25:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    var own = role == 0;
                    if (!own && (!ArenaNpcField.IsNpcRole(role) || _npcOwner[role] != participant)) break;
                    if (!own)
                    {
                        NoteRelayed(role, now);
                        ObserveNpc(role, (ushort)(ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 14) * 4),
                            (ushort)(ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 21, 14) * 4));
                        WatchStuck(role, (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 14) * 4,
                            (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 21, 14) * 4,
                            (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 35, 14) * 4,
                            (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 49, 14) * 4, now);
                        LedgerPath(role, payload, item.BodyOffset, now);
                    }
                    var lead = PathLead(role, own, payload, item.BodyOffset);
                    if (SpawnedRoleEvents && own) RelayOwnPath(participant, payload, item.BodyOffset, lead, relays); else
                    foreach (var other in SeatsExcept(participant))
                        if (TryRelayRole(other.Participant, participant, role, own, out var local))
                            RelayPathFor(RelayTo(relays, other.Participant), local, payload, item.BodyOffset, lead);
                    break;
                }
                case 26:
                {
                    _positions[participant] = ((int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 14) * 4 / 50,
                        (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 14, 14) * 4 / 50);
                    _placeReported[participant] = true;
                    if (SpawnedRoleEvents) RelayOwnMovement(participant, payload, item.BodyOffset, relays); else
                    foreach (var other in SeatsExcept(participant))
                        ArenaBattleCodec.RelayMovement(RelayTo(relays, other.Participant),
                            ArenaBattleCodec.RoleOf(other.Participant, participant), payload, item.BodyOffset);
                    if (PlayerMapShared) NoteMapMove(participant, payload, item.BodyOffset);
                    break;
                }
                case 15:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    var own = role == 0;
                    if (!own && (!ArenaNpcField.IsNpcRole(role) || _npcOwner[role] != participant)) break;
                    if (!own) NoteRelayed(role, now);
                    if (OwnerEventsBound && !own) RelayBoundFacing(participant, role, payload, item.BodyOffset, relays); else
                    if (SpawnedRoleEvents && own) RelayOwnFacing(participant, payload, item.BodyOffset, relays); else
                    foreach (var other in SeatsExcept(participant))
                        if (TryRelayRole(other.Participant, participant, role, own, out var local))
                            ArenaBattleCodec.RelayFacing(RelayTo(relays, other.Participant), local, payload, item.BodyOffset);
                    break;
                }
                case 17:
                    if (_majorCorpseAt is not null) MajorCorpseGone(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)));
                    // The owner released the role: its corpse removed at the end of the lying blink, or its answer to event 33: its held
                    // drop may go.
                    if (WithdrawAtCorpse) CorpseReported(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)), relays, now);
                    NoteCorpseGone(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)));
                    if (_ltFlasks is not null) LieutenantBodyGone(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)));
                    break;
                case 8:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    ObserveAnswer(participant, role, now);
                    _authorityCounters.Refusals++;
                    if (ViewsOn && ExitRefused(participant, role, now)) break;
                    if (ArenaNpcField.IsNpcRole(role) && _npcOwner[role] is >= 0 and var owner &&
                        (owner != participant || _transferTo[role] >= 0))
                        _handoverRetries[(participant, role)] = now + HandoverRetry;
                    // A refusal is an answer: only silence counts towards a takeover.
                    if (ArenaNpcField.IsNpcRole(role) && _npcOwner[role] == participant && _transferTo[role] >= 0)
                        _handoverAt[role] = now;
                    break;
                }
                case 7:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    ObserveAnswer(participant, role, now);
                    _handoverRetries.Remove((participant, role));
                    if (OwnerEventsBound) { ReleasedBound(participant, role, relays, authorized, now); break; }
                    if (ArenaNpcField.IsNpcRole(role) && _npcOwner[role] == participant && _transferTo[role] is >= 0 and var wanted)
                    {
                        _releasedInReport[role] = true;
                        _anyReleasedInReport = true;
                        // The old owner let the role go: the new one takes it (event 31, then event 43 below).
                        var heir = _seats[wanted] is { Populated: true, Connected: true } && !Silent(wanted, now) ? wanted : FallbackOwner(role, -1);
                        if (ViewsOn) heir = HeldHeir(role, ExitOf(role) ? participant : -1, heir, bound: false);
                        _transferTo[role] = NoOwner;
                        _handoverAt[role] = default;
                        _handoverSends[role] = 0;
                        if (heir < 0)
                        {
                            ForgetOwners([role]);
                            break;
                        }
                        _npcOwner[role] = heir;
                        _ownerSince[role] = now;
                        if (ViewOf(heir).TryLocal(role, out var granted))
                            ArenaBattleCodec.Authorize(RelayTo(relays, heir), granted);
                        authorized.Add(heir);
                        foreach (var other in PopulatedSeats(heir))
                            if (other.Participant != participant && HeldBy(other.Participant, role) && ViewOf(other.Participant).TryLocal(role, out var local))
                            {
                                ArenaBattleCodec.Handover(RelayTo(relays, other.Participant), (byte)heir, local);
                                NoteProbe(other.Participant, role, now);
                            }
                    }
                    break;
                }
                case 30:
                    if (BrokerOn) HandleStaleRequest(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)), now);
                    else NoteStaleRequest(participant, RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7)));
                    break;
                case 31:
                    _counters[participant] = (ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 17),
                        ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 17, 17));
                    break;
            }
        }
        foreach (var heir in authorized)
            ArenaBattleCodec.Activate(RelayTo(relays, heir));
        // The reporter's counters go first (S2C event 68); the S2C 10 path reads them.
        if (_counters[participant] is { } clock)
        {
            if (relays is LeanRelayMap)
                PrependClocksLean(relays, participant, clock);
            else
                foreach (var relay in relays.Values.Where(relay => relay.Count > 0))
                    relay.Prepend(ArenaBattleCodec.ClockFields(participant, clock.Frame, clock.Time));
        }
    }

    private static ArenaBattleCodec.Events RelayTo(Dictionary<int, ArenaBattleCodec.Events> relays, int participant)
    {
        if (!relays.TryGetValue(participant, out var relay))
            relays[participant] = relay = relays is LeanRelayMap lean ? lean.Fresh(participant) : new ArenaBattleCodec.Events();
        return relay;
    }

    /// <summary>Refused handovers again, and a line of each seat's event counts every 30 s.</summary>
    private void SyncTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (ViewsOn) FlushExits(now, outbound);
        foreach (var ((participant, role), due) in _handoverRetries.ToList())
        {
            if (now < due) continue;
            _handoverRetries.Remove((participant, role));
            if (OwnerEventsBound && !NpcBound(participant, role)) { RetryWithheld(participant, role); continue; }
            var target = _npcOwner[role] == participant ? _transferTo[role] : _npcOwner[role];
            if (target >= 0 && target != participant && _seats[participant] is { Populated: true, Connected: true } &&
                ViewOf(participant).TryLocal(role, out var local))
                Queue(outbound, participant, ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)target, local));
        }
        if (HandsOverSilent) SilentTick(now);
        CheckStalledHandovers(now, outbound);
        if (now >= _nextOwnershipCheck)
        {
            _nextOwnershipCheck = now + OwnershipCheckInterval;
            if (_authority.Broker == Configuration.NpcBrokerMode.Live)
                RunBroker(now, apply: true, outbound, full: true);
            else
            {
                MoveOwners(outbound);
                if (_authority.Broker == Configuration.NpcBrokerMode.Shadow)
                    RunBroker(now, apply: false, outbound);
            }
        }
        else if (BrokerLive && _groupAuthority.Values.Any(state => state.WantHeir >= 0))
            RunBroker(now, apply: true, outbound, full: false);
        LinkTick(now);
        if (BrokerOn) AuthorityTick(now);
        if (now < _nextTrafficLog) return;
        _nextTrafficLog = now + TrafficLogInterval;
        LogHitPhases();
        foreach (var seat in PopulatedSeats(-1))
        {
            var counts = Enumerable.Range(0, 64).Where(id => _traffic[seat.Participant, id] > 0)
                .Select(id => $"{id}x{_traffic[seat.Participant, id]}").ToList();
            var owned = _npcOwner.Count(owner => owner == seat.Participant);
            if (counts.Count > 0)
                EventsLine($"p{seat.Participant} client events [{string.Join(" ", counts)}], owns {owned} NPC role(s).");
        }
    }
}
