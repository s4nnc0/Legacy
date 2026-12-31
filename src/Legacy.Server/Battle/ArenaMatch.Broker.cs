namespace Legacy.Server.Battle;

/// <summary>The authority broker: which player owns each present NPC group.</summary>
public sealed partial class ArenaMatch
{
    private const int P0 = 0, P1 = 1, P2 = 2, P3 = 3;

    private bool UsableSeat(int participant) =>
        participant is >= 0 and < ArenaBattleCodec.RoleCount && !_gone[participant] &&
        _seats[participant] is { Populated: true, Connected: true };

    private bool IsEnemyTeam(int participant, int team) => Find(participant) is { } player && player.Team != team;

    private bool InAnyBaseCell((int X, int Z) place, int margin)
    {
        foreach (var item in Rules.Bases)
            if (place.X >= item.CellX * CellSize - margin && place.X < (item.CellX + 1) * CellSize + margin &&
                place.Z >= item.CellZ * CellSize - margin && place.Z < (item.CellZ + 1) * CellSize + margin)
                return true;
        return false;
    }

    /// <summary>Whether the group's AI can take this player by the rule of its kind (entry, or keeping with margins).</summary>
    private bool Reaches(int participant, ArenaNpcGroup group, CampaignNpcSource source, GroupAi ai, bool keeping)
    {
        var place = _positions[participant];
        switch (ai)
        {
            case GroupAi.Garrison:
                return CanEngage(participant, group, source, ai, keeping);
            case GroupAi.Field:
            {
                var reach = keeping ? KeepReach : EngageReach;
                if (Square(place, source.X, source.Z) > (long)reach * reach) return false;
                // A challenger stands clearly outside every base cell; an owner loses the group only clearly inside one.
                return keeping ? !InAnyBaseCell(place, -BaseCellMargin) : !InAnyBaseCell(place, BaseCellMargin);
            }
            case GroupAi.Roaming:
            {
                var reach = keeping ? KeepReach : EngageReach;
                var (x, z) = LeaderPlace(group);
                return Square(place, x, z) <= (long)reach * reach;
            }
            default:
                return false;
        }
    }

    /// <summary>1 fights it, 2 its AI reaches him, 3 near it, 4 none.</summary>
    private int AuthorityTier(int participant, ArenaNpcGroup group, CampaignNpcSource source, GroupAi ai, bool keeping, DateTimeOffset now)
    {
        if (now - GroupActive(group, participant, _activeAt) <= EngageWindow) return 1;
        if (Reaches(participant, group, source, ai, keeping)) return 2;
        var near = keeping ? KeepReach : EngageReach;
        return GroupDistance(participant, group) <= (long)near * near ? 3 : 4;
    }

    private int OwnedRoles(int participant)
    {
        var count = 0;
        for (var role = 8; role < _npcOwner.Length; role++)
            if (_npcOwner[role] == participant) count++;
        return count;
    }

    /// <summary>The owner a group should get when it has to change hands (spawn, a seat arriving or leaving, an orphan).</summary>
    private int ChooseOwner(ArenaNpcGroup group, int excluded, DateTimeOffset now)
    {
        if (_npcs.SourceOfRole(group.LeaderRole) is not { } source)
            return NearestSeat(group, excluded, living: true) is >= 0 and var any ? any : NearestSeat(group, excluded, living: false);
        var ai = AiOf(source);
        var holders = HolderMask(group);
        var best = NoOwner;
        var bestKey = (5, long.MaxValue);
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
        {
            if (p == excluded || !IsEnemyCandidate(p, source.Team) || Silent(p, now)) continue;
            if (!Holds(holders, p)) continue;
            var tier = AuthorityTier(p, group, source, ai, keeping: false, now);
            if (tier == 4 && GroupDistance(p, group) > (long)EnemyWatch * EnemyWatch) continue;
            var key = (tier, GroupDistance(p, group));
            if (key.CompareTo(bestKey) < 0) (best, bestKey) = (p, key);
        }
        if (best >= 0) return best;
        return NearestSeat(group, excluded, living: true) is >= 0 and var nearest ? nearest : NearestSeat(group, excluded, living: false);
    }

    private int NearestSeat(ArenaNpcGroup group, int excluded, bool living)
    {
        var holders = HolderMask(group);
        var best = NoOwner;
        var bestDistance = long.MaxValue;
        foreach (var seat in PopulatedSeats(excluded))
        {
            if (_gone[seat.Participant] || living && _down[seat.Participant] || Silent(seat.Participant, _clock())) continue;
            if (!Holds(holders, seat.Participant)) continue;
            var distance = GroupDistance(seat.Participant, group);
            if (distance < bestDistance) (best, bestDistance) = (seat.Participant, distance);
        }
        return best;
    }

    private readonly record struct Decision(int Heir, int Priority, string Reason, bool Strong);

    /// <summary>What the broker wants for a group now (<see cref="Decision.Heir"/> = owner or NoOwner: keep it).</summary>
    private Decision Decide(ArenaNpcGroup group, int owner, DateTimeOffset now)
    {
        var keep = new Decision(NoOwner, -1, "", false);
        if (_npcs.SourceOfRole(group.LeaderRole) is not { } source)
            return keep;
        var team = source.Team;
        var ai = AiOf(source);
        var state = AuthorityOf(group);
        var holders = HolderMask(group);
        // A seat whose view does not hold the group has no record of it: it is absent here.
        bool Enemy(int p) => IsEnemyCandidate(p, team) && Holds(holders, p) && !Silent(p, now);
        if (!UsableSeat(owner) || !Holds(holders, owner))
            return ChooseOwner(group, owner, now) is >= 0 and var heir ? new Decision(heir, P0, "owner gone", true) : keep;
        if (Silent(owner, now))
            return ChooseOwner(group, owner, now) is >= 0 and var reporting ? new Decision(reporting, P0, SilentOwnerReason, true) : keep;

        // Enemies near the group keep it from a friend of its team (friend guard).
        var enemyNear = false;
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
            if (Enemy(p) && GroupDistance(p, group) <= (long)EnemyWatch * EnemyWatch)
            {
                enemyNear = true;
                break;
            }
        if (enemyNear) state.EnemyNearAt = now;

        var ownerEnemy = IsEnemyCandidate(owner, team);
        var challenger = NoOwner;
        var challengerKey = (DateTimeOffset.MinValue, int.MinValue, long.MinValue);
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
        {
            if (p == owner || !Enemy(p)) continue;
            var active = GroupActive(group, p, _activeAt);
            if (now - active > EngageWindow) continue;
            var key = (active, -OwnedRoles(p), -GroupDistance(p, group));
            if (challenger < 0 || key.CompareTo(challengerKey) > 0) (challenger, challengerKey) = (p, key);
        }
        if (challenger >= 0)
        {
            var budgetSpent = state.Moves >= FlipBudget && now - state.MovesSince < FlipBudgetWindow;
            var grace = budgetSpent ? EngageWindow : ContestGrace;
            var ownerFought = ownerEnemy && now - Max(GroupActive(group, owner, _activeAt), LastEngagement(group, owner)) <= grace;
            var silentAsk = now - GroupActive(group, challenger, _silentAskAt) <= EngageWindow;
            var held = ownerEnemy && now - _ownerSince[group.LeaderRole] < MinimumOwnerHold && !silentAsk;
            if (!ownerFought && !held)
            {
                var strong = now - GroupActive(group, challenger, _strongAt) <= ContestGrace;
                var kind = silentAsk ? "asked (C2S 30)" : strong ? "fighting it" : "swings at it";
                return new Decision(challenger, P1, kind, strong);
            }
            if (held) _authorityCounters.BlockedHold++;
        }

        // The owner is an enemy that fell: another enemy near the group takes it at once; otherwise it waits for him.
        if (!ownerEnemy && _down[owner] && IsEnemyTeam(owner, team))
        {
            var heir = NoOwner;
            var heirKey = (5, long.MaxValue);
            for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
            {
                if (p == owner || !Enemy(p)) continue;
                var tier = AuthorityTier(p, group, source, ai, keeping: false, now);
                if (tier > 3) continue;
                var key = (tier, GroupDistance(p, group));
                if (key.CompareTo(heirKey) < 0) (heir, heirKey) = (p, key);
            }
            return heir >= 0 ? new Decision(heir, P1, "owner down, enemy near", false) : keep;
        }

        var ownerTier = ownerEnemy ? AuthorityTier(owner, group, source, ai, keeping: true, now) : 4;
        if (ownerEnemy && ownerTier <= 3)
        {
            // An owner who has left the group alone gives it to an enemy its AI takes: when the owner is only near it, to the nearest enemy
            // it reaches.
            var ownerIdle = now - Max(GroupActive(group, owner, _activeAt), LastEngagement(group, owner)) > EngageWindow;
            var reachOnly = ownerTier == 3 && ai != GroupAi.Other;
            var ownerFar = GroupDistance(owner, group) > (long)KeepAttackRange * KeepAttackRange;
            if (ownerIdle && (reachOnly || ownerFar))
            {
                var closer = NoOwner;
                var closerDistance = long.MaxValue;
                for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
                {
                    if (p == owner || !Enemy(p)) continue;
                    var tier = AuthorityTier(p, group, source, ai, keeping: false, now);
                    if (ai != GroupAi.Other && tier > 2) continue;
                    var distance = GroupDistance(p, group);
                    if (!reachOnly && distance > (long)AttackRange * AttackRange) continue;
                    if (distance < closerDistance) (closer, closerDistance) = (p, distance);
                }
                if (closer >= 0)
                    return new Decision(closer, P2, reachOnly ? ReachReason(ai, source) : "closer enemy", false);
            }
            return keep;
        }

        var claim = NoOwner;
        var claimKey = (5, long.MaxValue);
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
        {
            if (p == owner || !Enemy(p)) continue;
            var tier = AuthorityTier(p, group, source, ai, keeping: false, now);
            if (tier is < 2 or > 3) continue;
            var key = (tier, GroupDistance(p, group));
            if (key.CompareTo(claimKey) < 0) (claim, claimKey) = (p, key);
        }
        if (claim >= 0)
            return new Decision(claim, P2, claimKey.Item1 == 3 ? "enemy near" : ReachReason(ai, source), false);

        // Nobody fights it: the owner keeps it while an enemy is near, else a player near it takes custody when the owner is far.
        if (enemyNear) return keep;
        var ownerDistance = GroupDistance(owner, group);
        if (ownerDistance < (long)EnemyWatch * EnemyWatch) return keep;
        var custodian = NoOwner;
        var custodianKey = (2, long.MaxValue);
        foreach (var seat in PopulatedSeats(owner))
        {
            var p = seat.Participant;
            if (_down[p] || _gone[p] || !Holds(holders, p) || Silent(p, now)) continue;
            var distance = GroupDistance(p, group);
            if (distance > (long)CustodyNear * CustodyNear || distance * 4 > ownerDistance) continue;
            var friend = !IsEnemyTeam(p, team);
            if (friend && now - state.EnemyNearAt < FriendGuard) continue;
            var key = (friend ? 1 : 0, distance);
            if (key.CompareTo(custodianKey) < 0) (custodian, custodianKey) = (p, key);
        }
        return custodian >= 0 ? new Decision(custodian, P3, "custody: owner away", false) : keep;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static string ReachReason(GroupAi ai, CampaignNpcSource source) => ai switch
    {
        GroupAi.Garrison => $"in the cell of base {source.Base}",
        GroupAi.Field => "within the reach of its home",
        _ => "within its reach",
    };

    /// <summary>Whether the owner can still fight the group (an enemy its AI takes, or near a group of another kind).</summary>
    private bool OwnerCanFight(ArenaNpcGroup group, int owner, DateTimeOffset now)
    {
        if (_npcs.SourceOfRole(group.LeaderRole) is not { } source || !IsEnemyCandidate(owner, source.Team))
            return false;
        var ai = AiOf(source);
        var tier = AuthorityTier(owner, group, source, ai, keeping: true, now);
        return tier <= 2 || tier == 3 && ai == GroupAi.Other;
    }

    /// <summary>Whether every living member stands or attacks, so S2C 30 does not show.</summary>
    private int MotionClass(ArenaNpcGroup group, DateTimeOffset now)
    {
        var worst = 0;
        foreach (var role in LivingRoles(group))
        {
            var motion = _lastMotion[role];
            var cls = !_motionKnown[role] || motion == 0 ? 0
                : motion >= 150 ? (now - _lastMotionAt[role] <= ActionFresh ? 1 : 3)
                : motion is >= 1 and <= 5 or 0x8D ? 2 : 3;
            worst = Math.Max(worst, cls);
        }
        return worst; // 0 stand, 1 attack, 2 walking, 3 other
    }

    /// <summary>Every present group's decision, then the ready ones start in priority order within the caps.</summary>
    private void RunBroker(DateTimeOffset now, bool apply, Dictionary<long, List<byte[]>> outbound, bool full = true)
    {
        var living = PopulatedSeats(-1).Where(seat => !_down[seat.Participant]).Select(seat => seat.Participant).ToList();
        if (!PopulatedSeats(-1).Any()) return;
        var present = _npcs.Present();
        var ready = new List<(ArenaNpcGroup Group, Decision Decision, GroupAuthority State)>();
        foreach (var group in present)
        {
            var state = AuthorityOf(group);
            state.SeenAt = now;
            var owner = _npcOwner[group.LeaderRole];
            if (owner < 0)
            {
                if (apply && living.Count > 0) AdoptOrphan(group, living, now, outbound);
                continue;
            }
            if (apply && SilentMembersFollow(group, owner, living, now, outbound)) continue;
            if (RolesOf(group).Any(role => _transferTo[role] >= 0) && !Silent(owner, now)) continue;
            // Between the one-second passes only the groups with a pending want are looked at again.
            if (!full && state.WantHeir < 0) continue;
            if (full && state.LegacyEpoch != _authorityEpoch &&
                LegacyHeir(group, owner, living, now, out var legacyReason) is >= 0 and var legacy && legacy != owner)
            {
                state.LegacyEpoch = _authorityEpoch;
                _authorityCounters.LegacyWould++;
                if (legacyReason == "nearer") _authorityCounters.LegacyWouldNearer++;
            }
            var decision = Decide(group, owner, now);
            if (decision.Heir < 0 || decision.Heir == owner)
            {
                state.WantHeir = NoOwner;
                continue;
            }
            if (decision.Priority > P0)
            {
                // The guards protect an owner who can still fight the group.
                var canFight = OwnerCanFight(group, owner, now);
                var movedAt = state.PreviousOwner >= 0 ? Max(state.MovedAt, _ownerSince[group.LeaderRole]) : state.MovedAt;
                var flipBack = canFight && decision.Heir == state.PreviousOwner && now - movedAt < FlipBackGuard;
                if (flipBack && !(decision.Priority == P1 && now - GroupActive(group, decision.Heir, _strongAt) <= ContestGrace))
                {
                    _authorityCounters.BlockedFlipBack++;
                    state.WantHeir = NoOwner;
                    continue;
                }
                if (now - state.MovesSince >= FlipBudgetWindow) (state.Moves, state.MovesSince) = (0, now);
                if (canFight && state.Moves >= FlipBudget && decision.Priority >= P2)
                {
                    _authorityCounters.BlockedBudget++;
                    state.WantHeir = NoOwner;
                    continue;
                }
                if (decision.Priority == P3 && now - movedAt < CustodyHold)
                {
                    _authorityCounters.BlockedCustodyHold++;
                    state.WantHeir = NoOwner;
                    continue;
                }
            }
            // Dwell: the same heir and priority without a break.
            if (state.WantHeir != decision.Heir || state.WantPriority != decision.Priority)
                (state.WantHeir, state.WantPriority, state.WantReason, state.WantSince, state.ReadySince) =
                    (decision.Heir, decision.Priority, decision.Reason, now, default);
            var dwell = decision.Priority switch { P2 => ClaimDwell, P3 => CustodyDwell, _ => TimeSpan.Zero };
            if (now - state.WantSince < dwell) continue;
            // A safe moment: every member stands or attacks; a claim waits at most 1 s, custody 3 s.
            if (state.ReadySince == default) state.ReadySince = now;
            var motion = MotionClass(group, now);
            var wait = decision.Priority switch { P2 => ClaimSafeWait, P3 => CustodySafeWait, _ => TimeSpan.Zero };
            if (motion >= 2 && now - state.ReadySince < wait) continue;
            if (decision.Priority >= P2)
            {
                var waited = (int)(now - state.ReadySince).TotalMilliseconds;
                _authorityCounters.SafeWaited++;
                _authorityCounters.SafeWaitSumMs += waited;
                _authorityCounters.SafeWaitMaxMs = Math.Max(_authorityCounters.SafeWaitMaxMs, waited);
                _authorityCounters.Released[motion]++;
            }
            ready.Add((group, decision with { Reason = state.WantReason.Length > 0 ? state.WantReason : decision.Reason }, state));
        }
        foreach (var gone in _groupAuthority.Where(item => item.Value.SeenAt < now).Select(item => item.Key).ToList())
            _groupAuthority.Remove(gone);
        if (ready.Count == 0) return;

        var perHeir = new Dictionary<int, int>();
        var started = SilentStarted(perHeir);
        var moves = new List<(ushort Role, int Owner, int Heir)>();
        foreach (var (group, decision, state) in ready.OrderBy(item => item.Decision.Priority).ThenBy(item => item.State.WantSince))
        {
            var owner = _npcOwner[group.LeaderRole];
            var roles = RolesOf(group).Where(role => _npcOwner[role] == owner).ToList();
            if (!apply && state.ShadowEpoch == _authorityEpoch)
            {
                state.WantHeir = NoOwner;
                continue;
            }
            perHeir.TryGetValue(decision.Heir, out var heirCount);
            if (started + roles.Count > RolesPerTick || heirCount + roles.Count > RolesPerHeirPerTick)
            {
                _authorityCounters.CapDeferred++;
                continue;
            }
            started += roles.Count;
            perHeir[decision.Heir] = heirCount + roles.Count;
            var source = _npcs.SourceOfRole(group.LeaderRole);
            var toFriend = source is not null && !IsEnemyTeam(decision.Heir, source.Team);
            _authorityCounters.Moves[decision.Priority]++;
            _authorityCounters.Roles += roles.Count;
            if (toFriend) _authorityCounters.ToFriend++;
            if (toFriend && now - state.EnemyNearAt < FriendGuard) _authorityCounters.ToFriendEnemyNear++;
            if (decision.Heir == state.PreviousOwner && now - state.MovedAt < FlipBackGuard) _authorityCounters.FlipBacks++;
            if (TransferLineAllowed(now))
                AuthorityLine($"NPC group {group.Object.ObjectId} team {source?.Team} {(source is null ? "?" : AiOf(source))} " +
                    $"p{owner}->p{decision.Heir} [P{decision.Priority} {decision.Reason}] {(IsEnemyTeam(owner, source?.Team ?? -1) ? "enemy" : "friend")}->" +
                    $"{(toFriend ? "friend" : "enemy")}, {roles.Count} role(s); motion {MotionName(MotionClass(group, now))}; waited " +
                    $"{(state.ReadySince == default ? 0 : (int)(now - state.ReadySince).TotalMilliseconds)} ms{(apply ? "" : " (shadow)")}");
            state.WantHeir = NoOwner;
            if (!apply)
            {
                state.ShadowEpoch = _authorityEpoch;
                continue;
            }
            if (decision.Priority == P0)
            {
                if (Silent(owner, now)) TakeFromSilent(group, now);
                AdoptOrphan(group, living.Count > 0 ? living : [decision.Heir], now, outbound, decision.Heir,
                    decision.Reason == SilentOwnerReason ? "had a silent owner" : "had no owner");
            }
            else
            {
                foreach (var role in roles)
                {
                    ClearExit(role);
                    _transferTo[role] = decision.Heir;
                    _handoverAt[role] = now;
                    _handoverSends[role] = 1;
                    moves.Add((role, owner, decision.Heir));
                }
            }
            state.PreviousOwner = owner;
            state.MovedAt = now;
            if (now - state.MovesSince >= FlipBudgetWindow) (state.Moves, state.MovesSince) = (0, now);
            state.Moves++;
        }
        _authorityCounters.MaxPerTick = Math.Max(_authorityCounters.MaxPerTick, started);
        if (perHeir.Count > 0) _authorityCounters.MaxPerHeir = Math.Max(_authorityCounters.MaxPerHeir, perHeir.Values.Max());
        if (moves.Count == 0) return;
        // The old owner lets go first (event 30 → C2S 7); the other seats learn the new owner when it has (case 7).
        foreach (var seat in PopulatedSeats(-1))
        {
            var packets = new List<byte[]>();
            var view = ViewOf(seat.Participant);
            foreach (var chunk in moves.Where(item => item.Owner == seat.Participant && view.TryLocal(item.Role, out _)).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var (role, _, heir) in chunk)
                {
                    if (!view.TryLocal(role, out var local)) continue;
                    ArenaBattleCodec.Handover(events, (byte)heir, local);
                    NoteProbe(seat.Participant, role, now);
                }
                packets.Add(events.Build(seat.Sequence));
            }
            if (packets.Count > 0) Queue(outbound, seat.Participant, packets);
        }
    }

    private static string MotionName(int motionClass) => motionClass switch { 0 => "stand", 1 => "attack", 2 => "walking", _ => "other" };

    /// <summary>
    /// A player's own action report (role 0): a new attack start (motion 150 or more with a new start clock) next to a member of an enemy
    /// group is a swing at it.
    /// </summary>
    private void ObserveSwing(int participant, ClientActionEvent action, DateTimeOffset now)
    {
        if (action.Motion < 150 || Find(participant) is not { } player) return;
        if (action.ActionValue == _lastOwnStart[participant]) return;
        _lastOwnStart[participant] = action.ActionValue;
        var bestRole = (ushort)0;
        var bestDistance = (long)SwingReach * SwingReach + 1;
        for (var index = 8; index < _npcPlaced.Length; index++)
        {
            var role = (ushort)index;
            if (!_npcPlaced[role] || _npcs.HealthOf(role) == 0 || _npcs.TeamOf(role) is var team && (team < 0 || team == player.Team))
                continue;
            var dx = (long)_npcPlaces[role].X - action.X;
            var dz = (long)_npcPlaces[role].Z - action.Z;
            var distance = dx * dx + dz * dz;
            if (distance < bestDistance) (bestRole, bestDistance) = (role, distance);
        }
        if (bestRole == 0) return;
        var objectId = _npcs.ObjectOf(bestRole) ?? 0;
        var fighting = now - Max(ActiveOfRole(bestRole, participant), EngagedOfRole(bestRole, participant)) <= EngageWindow;
        var repeat = _swingObject[participant] == objectId && now - _swingAt[participant] <= SwingConfirm;
        (_swingObject[participant], _swingAt[participant]) = (objectId, now);
        if (repeat || fighting)
        {
            _authorityCounters.SwingConfirmed++;
            NoteActive(bestRole, participant, Activity.Swing, now);
        }
        else _authorityCounters.SwingUnconfirmed++;
    }

    private readonly uint[] _lastOwnStart = new uint[ArenaBattleCodec.RoleCount];
    private readonly ushort[] _swingObject = new ushort[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _swingAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    private DateTimeOffset ActiveOfRole(ushort role, int participant) => _activeAt[role * ArenaBattleCodec.RoleCount + participant];

    private DateTimeOffset EngagedOfRole(ushort role, int participant) => _engagedAt[role * ArenaBattleCodec.RoleCount + participant];

    /// <summary>C2S 30: the client hit a role it does not own that has had no relay for 120 frames.</summary>
    private void HandleStaleRequest(int participant, ushort role, DateTimeOffset now)
    {
        NoteStaleRequest(participant, role);
        var link = LinkOf(participant);
        if (!ArenaNpcField.IsNpcRole(role))
        {
            link.StalePvp++;
            _authorityCounters.StalePvp++;
            return;
        }
        link.StaleNpc++;
        ref var asked = ref _askAt[role * ArenaBattleCodec.RoleCount + participant];
        if (now - asked < StaleDedupe)
        {
            _authorityCounters.StaleDuplicate++;
            return;
        }
        asked = now;
        var team = _npcs.TeamOf(role);
        if (team < 0 || !IsEnemyCandidate(participant, team))
        {
            _authorityCounters.StaleFriendly++;
            return;
        }
        var group = _npcs.Present().FirstOrDefault(item => RolesOf(item).Contains(role));
        if (group is null || GroupDistance(participant, group) > (long)KeepReach * KeepReach) return;
        var silent = now - _lastRelayedAt[role] >= StaleSilence;
        if (silent) _authorityCounters.StaleMoved++;
        else _authorityCounters.StaleRelaying++;
        NoteActive(role, participant, Activity.Request, now, silent);
    }

    /// <summary>The broker's 30-s line.</summary>
    private void AuthorityTick(DateTimeOffset now)
    {
        if (now < _nextAuthorityLog) return;
        _nextAuthorityLog = now + TrafficLogInterval;
        var c = _authorityCounters;
        var groups = c.Moves.Sum();
        _authorityEpoch++;
        AuthorityLine($"authority 30s {_authority.Broker.ToString().ToLowerInvariant()}: moves P0 {c.Moves[0]} P1 {c.Moves[1]} P2 " +
            $"{c.Moves[2]} P3 {c.Moves[3]} = {groups} group(s)/{c.Roles} role(s) (max/tick {c.MaxPerTick}, max/heir {c.MaxPerHeir}); to " +
            $"friend {c.ToFriend} (enemy near {c.ToFriendEnemyNear}); flip-backs<10s {c.FlipBacks}; blocked hold/flip-back/budget/" +
            $"custody-hold {c.BlockedHold}/{c.BlockedFlipBack}/{c.BlockedBudget}/{c.BlockedCustodyHold}; cap deferred {c.CapDeferred}; " +
            $"safe waited avg/max {(c.SafeWaited == 0 ? 0 : c.SafeWaitSumMs / c.SafeWaited)}/{c.SafeWaitMaxMs} ms, released " +
            $"stand/attack/walking/other {c.Released[0]}/{c.Released[1]}/{c.Released[2]}/{c.Released[3]}; C2S 30 npc " +
            $"silent/relaying/friendly/duplicate {c.StaleMoved}/{c.StaleRelaying}/{c.StaleFriendly}/{c.StaleDuplicate}, pvp " +
            $"{c.StalePvp}; swings confirmed/unconfirmed {c.SwingConfirmed}/{c.SwingUnconfirmed}; answers avg/max " +
            $"{(c.Answers == 0 ? 0 : c.AnswerSumMs / c.Answers)}/{c.AnswerMaxMs} ms (n {c.Answers}, late {c.AnswersLate}), C2S 8 {c.Refusals}; " +
            $"resent {c.Resends}, taken over unanswered {c.Takeovers}; the plain rule would " +
            $"move {c.LegacyWould} ({c.LegacyWouldNearer} nearer); owners " +
            string.Join(" ", PopulatedSeats(-1).Select(seat => $"p{seat.Participant}:{OwnedRoles(seat.Participant)}")));
        c.Clear();
    }
}
