using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>Who owns an NPC group: the enemy player it can fight.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>A fight this recent makes the fighter the group's owner.</summary>
    public static readonly TimeSpan EngageWindow = TimeSpan.FromSeconds(3);

    /// <summary>An owner that fought the group this recently keeps it against another fighter.</summary>
    public static readonly TimeSpan ContestGrace = TimeSpan.FromMilliseconds(1500);

    /// <summary>An enemy owner keeps a group this long after taking it.</summary>
    public static readonly TimeSpan MinimumOwnerHold = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A handover the old owner neither answers (C2S 7) nor refuses (C2S 8, which restarts this wait) is sent again after this.
    /// </summary>
    public static readonly TimeSpan HandoverAnswerTimeout = TimeSpan.FromSeconds(3);

    /// <summary>After this many unanswered sends the role goes to its heir anyway.</summary>
    public const int HandoverSends = 3;

    /// <summary>The AI's reach around a group's home, in authored units.</summary>
    public const int EngageReach = 30;

    /// <summary>An owner keeps a group while within this reach, a margin over <see cref="EngageReach"/>.</summary>
    public const int KeepReach = 34;

    /// <summary>An owner keeps a garrison while within this many authored units outside the base cell.</summary>
    public const int KeepCellMargin = 3;

    private const int CellSize = 50;

    private enum GroupAi { Other, Garrison, Field, Roaming }

    private readonly DateTimeOffset[] _engagedAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _ownerSince = new DateTimeOffset[NpcIds.Capacity];
    private readonly DateTimeOffset[] _handoverAt = new DateTimeOffset[NpcIds.Capacity];
    private readonly byte[] _handoverSends = new byte[NpcIds.Capacity];
    private int _staleRequestTrace;
    private DateTimeOffset _ownerLogWindow;
    private int _ownerLogLines;

    /// <summary>At most 60 ownership lines a minute per match, written while the match lock is held.</summary>
    private bool OwnerLogAllowed(DateTimeOffset now)
    {
        if (now - _ownerLogWindow >= TimeSpan.FromMinutes(1))
        {
            _ownerLogWindow = now;
            _ownerLogLines = 0;
        }
        return _ownerLogLines++ < 60;
    }

    /// <summary>A present group nobody owns (every seat was gone, or a heir vanished).</summary>
    private void AdoptOrphan(ArenaNpcGroup group, IReadOnlyList<int> living, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound,
        int chosen = NoOwner, string was = "had no owner")
    {
        var heir = chosen >= 0 ? chosen : BrokerLive ? ChooseOwner(group, NoOwner, now) : PreferredOwner(group, NoOwner, now, out _);
        if (heir < 0)
        {
            var (x, z) = LeaderPlace(group);
            var holders = HolderMask(group);
            IReadOnlyList<int> candidates = ViewsOn ? living.Where(participant => Holds(holders, participant)).ToList() : living;
            // No seat's view holds the group: no client has its records, so none runs its AI and it has no owner.
            if (candidates.Count == 0)
                return;
            heir = candidates.OrderBy(participant => Square(_positions[participant], x, z)).ThenBy(participant => participant).First();
        }
        var roles = RolesOf(group).ToList();
        foreach (var role in roles)
        {
            _npcOwner[role] = heir;
            _transferTo[role] = NoOwner;
            _ownerSince[role] = now;
        }
        foreach (var seat in PopulatedSeats(-1))
        {
            var events = new ArenaBattleCodec.Events();
            var view = ViewOf(seat.Participant);
            foreach (var role in roles)
            {
                if (!HeldBy(seat.Participant, role) || !view.TryLocal(role, out var local)) continue;
                if (seat.Participant == heir) ArenaBattleCodec.Authorize(events, local);
                else
                {
                    ArenaBattleCodec.Handover(events, (byte)heir, local);
                    NoteProbe(seat.Participant, role, now);
                }
            }
            if (seat.Participant == heir) ArenaBattleCodec.Activate(events);
            Queue(outbound, seat.Participant, events);
        }
        if (OwnerLogAllowed(now))
            ConsoleLog.Info($"Arena match {Id}: NPC group {group.Object.ObjectId} {was}; p{heir} takes it.");
    }

    /// <summary>A hit between an NPC role and an enemy player: that player fights the role's group.</summary>
    private void NoteEngagement(ushort role, int participant, DateTimeOffset now)
    {
        if (!ArenaNpcField.IsNpcRole(role) || participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        // Every living member records the fight, so the group keeps it when the member that was hit falls.
        foreach (var member in _npcs.RolesOfGroupOf(role))
            if (member != 0)
                _engagedAt[member * ArenaBattleCodec.RoleCount + participant] = now;
        _engagedAt[role * ArenaBattleCodec.RoleCount + participant] = now;
        if (_npcOwner[role] != participant && _transferTo[role] < 0)
            _nextOwnershipCheck = now;
    }

    private void ForgetEngagementOf(int participant)
    {
        ForgetAuthorityOf(participant);
        for (var role = 0; role < _ownerSince.Length; role++)
            _engagedAt[role * ArenaBattleCodec.RoleCount + participant] = default;
        _nextOwnershipCheck = _clock();
    }

    /// <summary>A role taken by a new group starts with no fights and a fresh hold.</summary>
    private void ResetEngagement(ushort role, DateTimeOffset now)
    {
        Array.Clear(_engagedAt, role * ArenaBattleCodec.RoleCount, ArenaBattleCodec.RoleCount);
        ResetAuthority(role);
        _ownerSince[role] = now;
        _handoverAt[role] = default;
        _handoverSends[role] = 0;
    }

    private DateTimeOffset LastEngagement(ArenaNpcGroup group, int participant)
    {
        var last = DateTimeOffset.MinValue;
        foreach (var role in RolesOf(group))
            if (_engagedAt[role * ArenaBattleCodec.RoleCount + participant] is var at && at > last)
                last = at;
        return last;
    }

    /// <summary>A living, connected player of another team than the group (every player is hostile to team 2).</summary>
    private bool IsEnemyCandidate(int participant, int team) =>
        participant is >= 0 and < ArenaBattleCodec.RoleCount && _seats[participant] is { Populated: true, Connected: true } &&
        !_gone[participant] && !_down[participant] && Find(participant) is { } player && player.Team != team;

    private GroupAi AiOf(CampaignNpcSource source)
    {
        if (source.Base >= 0 && source.Unit >= 1)
            return GroupAi.Garrison;
        if (Rules.Layouts is not { } layouts || !layouts.TryGetPrototype(source.Prototype, out var prototype))
            return source.Base >= 0 ? GroupAi.Field : GroupAi.Other;
        return prototype.Type switch
        {
            2 => GroupAi.Roaming,
            1 or 3 or 7 or 8 => GroupAi.Field,
            _ => GroupAi.Other,
        };
    }

    private (int X, int Z) LeaderPlace(ArenaNpcGroup group)
    {
        var leader = group.LeaderRole;
        return _npcPlaced[leader] ? (_npcPlaces[leader].X / 50, _npcPlaces[leader].Z / 50) : (group.Object.X, group.Object.Z);
    }

    private bool InAnyBaseCell((int X, int Z) place)
    {
        foreach (var item in Rules.Bases)
            if (item.CellX == place.X / CellSize && item.CellZ == place.Z / CellSize)
                return true;
        return false;
    }

    /// <summary>Whether the group's AI can take this player as its target when his client owns it.</summary>
    private bool CanEngage(int participant, ArenaNpcGroup group, CampaignNpcSource source, GroupAi ai, bool keeping)
    {
        var place = _positions[participant];
        switch (ai)
        {
            case GroupAi.Garrison:
            {
                var home = Rules.Bases.FirstOrDefault(item => item.Index == source.Base);
                if (home is null) return false;
                var margin = keeping ? KeepCellMargin : 0;
                return place.X >= home.CellX * CellSize - margin && place.X < (home.CellX + 1) * CellSize + margin &&
                       place.Z >= home.CellZ * CellSize - margin && place.Z < (home.CellZ + 1) * CellSize + margin;
            }
            case GroupAi.Field:
            {
                var reach = keeping ? KeepReach : EngageReach;
                return Square(place, source.X, source.Z) <= (long)reach * reach && !InAnyBaseCell(place);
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

    /// <summary>
    /// The owner a present group should have now and why, or <see cref="NoOwner"/> when no enemy qualifies (the distance rule then
    /// decides).
    /// </summary>
    private int PreferredOwner(ArenaNpcGroup group, int owner, DateTimeOffset now, out string reason)
    {
        reason = "";
        var leader = group.LeaderRole;
        if (_npcs.SourceOfRole(leader) is not { } source)
            return NoOwner;
        var team = source.Team;
        var holders = HolderMask(group);
        // A seat whose view does not hold the group has no record of it: it is absent here.
        bool Enemy(int p) => IsEnemyCandidate(p, team) && Holds(holders, p);
        var ownerFights = owner >= 0 && Enemy(owner);
        if (ownerFights && now - _ownerSince[leader] < MinimumOwnerHold)
            return owner;
        if (ownerFights && now - LastEngagement(group, owner) <= ContestGrace)
            return owner;
        var fighter = NoOwner;
        var fought = DateTimeOffset.MinValue;
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (!Enemy(participant)) continue;
            var at = LastEngagement(group, participant);
            if (at > fought) (fighter, fought) = (participant, at);
        }
        if (fighter >= 0 && now - fought <= EngageWindow)
        {
            reason = "fighting it";
            return fighter;
        }
        var ai = AiOf(source);
        if (ai == GroupAi.Other)
            return NoOwner;
        if (ownerFights && CanEngage(owner, group, source, ai, keeping: true))
            return owner;
        var (x, z) = ai == GroupAi.Field ? (source.X, source.Z) : LeaderPlace(group);
        var best = NoOwner;
        var bestDistance = long.MaxValue;
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (!Enemy(participant) || !CanEngage(participant, group, source, ai, keeping: false)) continue;
            var distance = Square(_positions[participant], x, z);
            if (distance < bestDistance) (best, bestDistance) = (participant, distance);
        }
        if (best >= 0)
            reason = ai switch
            {
                GroupAi.Garrison => $"in the cell of base {source.Base}",
                GroupAi.Field => "within the reach of its home",
                _ => "within its reach",
            };
        return best;
    }

    /// <summary>
    /// Handovers that got no answer are sent again; after <see cref="HandoverSends"/> sends the heir takes the role (a participant-slot
    /// actor releases it silently).
    /// </summary>
    private void CheckStalledHandovers(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        List<(ushort Role, int Heir)>? completed = null;
        for (var index = 0; index < _transferTo.Length; index++)
        {
            var role = (ushort)index;
            var heir = _transferTo[role];
            if (heir < 0 || _handoverAt[role] == default || now - _handoverAt[role] < HandoverAnswerTimeout) continue;
            var owner = _npcOwner[role];
            if (owner >= 0 && _handoverRetries.ContainsKey((owner, role))) continue;
            if (ViewsOn && ExitStalled(role, owner, now)) continue;
            if (_handoverSends[role] < HandoverSends && owner >= 0 && _seats[owner] is { Populated: true, Connected: true } seat)
            {
                _handoverSends[role]++;
                _handoverAt[role] = now;
                _authorityCounters.Resends++;
                if (ViewOf(owner).TryLocal(role, out var local))
                    Queue(outbound, owner, ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)heir, local));
                continue;
            }
            (completed ??= []).Add((role, heir));
        }
        if (completed is null) return;
        _authorityCounters.Takeovers += completed.Count;
        // One event 43 per heir after its roles.
        var activated = new HashSet<int>();
        foreach (var (role, heir) in completed)
            if (CompleteHandover(role, heir, now, outbound, activate: false) is >= 0 and var taker)
                activated.Add(taker);
        foreach (var heir in activated)
            Queue(outbound, heir, ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()));
        if (OwnerLogAllowed(now))
            ConsoleLog.Info($"Arena match {Id}: {completed.Count} NPC role(s) taken over without an answer from the old owner " +
                $"({string.Join(", ", completed.Take(12).Select(item => $"{item.Role}: p{item.Heir}"))}).");
    }

    /// <summary>
    /// A handover finished outside a report: the heir gets event 31 then 43, every other seat event 30 for its owner record.
    /// </summary>
    private int CompleteHandover(ushort role, int heir, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound, bool activate = true)
    {
        if (OwnerEventsBound) return CompleteHandoverBound(role, heir, now, outbound, activate);
        var old = _npcOwner[role];
        _transferTo[role] = NoOwner;
        _handoverAt[role] = default;
        _handoverSends[role] = 0;
        if (_seats[heir] is not { Populated: true, Connected: true } || Silent(heir, now))
        {
            heir = FallbackOwner(role, -1);
            if (heir < 0)
            {
                ForgetOwners([role]);
                return NoOwner;
            }
        }
        if (ViewsOn && (heir = HeldHeir(role, -1, heir, bound: false)) < 0)
        {
            ForgetOwners([role]);
            return NoOwner;
        }
        _npcOwner[role] = heir;
        _ownerSince[role] = now;
        var authorize = new ArenaBattleCodec.Events();
        if (ViewOf(heir).TryLocal(role, out var granted))
            ArenaBattleCodec.Authorize(authorize, granted);
        Queue(outbound, heir, activate ? ArenaBattleCodec.Activate(authorize) : authorize);
        foreach (var seat in PopulatedSeats(heir))
            if (seat.Participant != old && HeldBy(seat.Participant, role) && ViewOf(seat.Participant).TryLocal(role, out var local))
            {
                Queue(outbound, seat.Participant, ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)heir, local));
                NoteProbe(seat.Participant, role, now);
            }
        return heir;
    }

    /// <summary>
    /// The seat that takes a role whose heir is gone: the living present player nearest to the group, else any present one.
    /// </summary>
    private int FallbackOwner(ushort role, int excluded)
    {
        if (BrokerLive && _npcs.Present().FirstOrDefault(item => RolesOf(item).Contains(role)) is { } group &&
            ChooseOwner(group, excluded, _clock()) is >= 0 and var chosen)
            return chosen;
        var place = _npcPlaced[role] ? (_npcPlaces[role].X / 50, _npcPlaces[role].Z / 50) : (0, 0);
        var holders = RoleHolderMask(role);
        var best = NoOwner;
        var bestKey = (1, long.MaxValue);
        foreach (var seat in PopulatedSeats(excluded))
        {
            if (!Holds(holders, seat.Participant)) continue;
            var key = (HeirRank(seat.Participant), Square(_positions[seat.Participant], place.Item1, place.Item2));
            if (key.CompareTo(bestKey) < 0 || best < 0) (best, bestKey) = (seat.Participant, key);
        }
        return best;
    }

    /// <summary>C2S 30: the client hit a role it does not own whose relays are stale.</summary>
    private void NoteStaleRequest(int participant, ushort role)
    {
        if (_staleRequestTrace++ >= 100) return;
        ConsoleLog.Info($"Arena match {Id}: p{participant} asks about role {role} (C2S 30)" +
            (ArenaNpcField.IsNpcRole(role) ? $", NPC team {_npcs.TeamOf(role)}, owner p{_npcOwner[role]}" : ", a player role") + ".");
    }
}
