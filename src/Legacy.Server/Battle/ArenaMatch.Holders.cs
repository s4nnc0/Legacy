namespace Legacy.Server.Battle;

/// <summary>testing.npcViews wide: who may own an NPC group.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>A third refusal (C2S 8) of the same role ends its handover before an exit.</summary>
    public const int ExitRefusals = 3;

    /// <summary>Under wide: the role's last handover was started for its owner's exit (<see cref="ReleaseReady"/>).</summary>
    private bool[]? _exitHandover;

    /// <summary>Under wide: the refusals (C2S 8) of the role's handover before an exit.</summary>
    private byte[]? _exitRefused;

    /// <summary>Under wide, per layout object: when its last handover before an exit ended without the heir.</summary>
    private DateTimeOffset[]? _exitEndedAt;

    /// <summary>Handovers before an exit to send (S2C 30 naming the heir, to the owner) and owners to grant again (S2C 31, 43).</summary>
    private readonly List<(ushort Role, int Owner, int Heir)> _exitStarts = [];
    private readonly List<(ushort Role, int Owner)> _exitGrants = [];

    /// <summary>
    /// Under wide: the members of the asked group that the seat owns (<see cref="OwnedOf"/>), one list for the match, filled again at each
    /// ask before an exit, so an ask builds no list.
    /// </summary>
    private readonly List<ushort> _exitOwned = new(8);

    private int _exitsStarted, _exitsEnded, _exitsDormant;

    /// <summary>Under wide, per seat since the last exits line.</summary>
    private int[]? _exitWindow;

    private DateTimeOffset _nextExitsLog;

    private const int ExitColumns = 5;
    private const int ExitAsked = 0, ExitReleased = 1, ExitBegun = 2, ExitUnanswered = 3, ExitLeft = 4;

    /// <summary>The seats that hold the group (bit s = seat s): every seat under a phase without views.</summary>
    private byte HolderMask(ArenaNpcGroup group) =>
        !ViewsOn ? ArenaNpcField.AllSeats : _npcs.HoldersOf(group.Object.ObjectId);

    private byte RoleHolderMask(ushort id) =>
        !ViewsOn || _npcs.ObjectOf(id) is not { } objectId ? ArenaNpcField.AllSeats
            : _npcs.HoldersOf(objectId);

    private static bool Holds(byte holders, int participant) =>
        participant is >= 0 and < ArenaBattleCodec.RoleCount && (holders >> participant & 1) != 0;

    /// <summary>
    /// Under wide: the seat's view holds the id's group, so its client has the role's record from that group's S2C 29 and S2C 30 and 31 of
    /// it act on that group's actor.
    /// </summary>
    private bool HeldBy(int seat, ushort id) => !ViewsOn || Holds(RoleHolderMask(id), seat);

    /// <summary>The role's pending handover was started for its owner's exit.</summary>
    private bool ExitOf(ushort role) => _exitHandover is { } exits && role < exits.Length && exits[role] && _transferTo[role] >= 0;

    /// <summary>A handover the broker starts is not one before an exit.</summary>
    private void ClearExit(ushort role)
    {
        if (_exitHandover is { } exits && role < exits.Length)
            exits[role] = false;
    }

    /// <summary>The view manager's question (the seat's mandatory class 1).</summary>
    partial void HandoverPending(int seat, ushort id, ref bool pending)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount || _npcs.ObjectOf(id) is not { } objectId)
            return;
        var roles = _npcs.RolesOfGroupOf(id);
        var owns = false;
        for (var index = 0; index < roles.Count; index++)
        {
            var role = roles[index];
            if (role == 0 || _npcOwner[role] != seat)
                continue;
            if (_transferTo[role] >= 0)
            {
                pending = true;
                return;
            }
            owns = true;
        }
        if (owns && ExitCooling(objectId, _clock()))
            pending = true;
    }

    /// <summary>
    /// The view manager asks right before the layout object's group leaves the seat's view (its S2C 33 to the seat): true lets it go now.
    /// </summary>
    internal bool ReleaseReady(int seat, ushort objectId)
    {
        if (!ViewsOn || seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return true;
        var now = _clock();
        var window = ExitWindow(now);
        window[seat * ExitColumns + ExitAsked]++;
        var owned = OwnedOf(seat, objectId);
        if (owned.Count == 0)
        {
            window[seat * ExitColumns + ExitReleased]++;
            return true;
        }
        if (ExitWaits(objectId, owned, now))
            return false;
        return BeginExit(seat, objectId, owned, now, window);
    }

    /// <summary>The members of the layout object's group that the seat owns, in member order (the leader last).</summary>
    private List<ushort> OwnedOf(int seat, ushort objectId)
    {
        var owned = _exitOwned;
        _npcs.PresentRolesOf(objectId, owned);
        var kept = 0;
        for (var index = 0; index < owned.Count; index++)
            if (_npcOwner[owned[index]] == seat)
                owned[kept++] = owned[index];
        owned.RemoveRange(kept, owned.Count - kept);
        return owned;
    }

    /// <summary>
    /// The seat owns <paramref name="owned"/> and none of them waits: the handover of those members before the exit starts (the group
    /// stays), or the last holder lets the group go without an owner.
    /// </summary>
    private bool BeginExit(int seat, ushort objectId, List<ushort> owned, DateTimeOffset now, int[] window)
    {
        if (_npcs.Present().FirstOrDefault(item => item.Object.ObjectId == objectId) is not { } group)
        {
            window[seat * ExitColumns + ExitReleased]++;
            return true;
        }
        var heir = ExitHeir(group, seat, now);
        if (heir < 0)
        {
            // The last holder: no client keeps a record of the group, so none runs its AI.
            ForgetOwners(owned);
            _exitsDormant++;
            window[seat * ExitColumns + ExitLeft]++;
            window[seat * ExitColumns + ExitReleased]++;
            return true;
        }
        _exitHandover ??= new bool[NpcIds.Capacity];
        _exitRefused ??= new byte[NpcIds.Capacity];
        foreach (var role in owned)
        {
            _transferTo[role] = heir;
            _handoverAt[role] = now;
            _handoverSends[role] = 1;
            _exitHandover[role] = true;
            _exitRefused[role] = 0;
            _exitStarts.Add((role, seat, heir));
        }
        _exitsStarted++;
        window[seat * ExitColumns + ExitBegun]++;
        return false;
    }

    private bool ExitWaits(ushort objectId, List<ushort> owned, DateTimeOffset now)
    {
        for (var index = 0; index < owned.Count; index++)
            if (_transferTo[owned[index]] >= 0)
                return true;
        return ExitCooling(objectId, now);
    }

    /// <summary>
    /// The object's last handover before an exit ended without the heir less than <see cref="HandoverAnswerTimeout"/> ago.
    /// </summary>
    private bool ExitCooling(ushort objectId, DateTimeOffset now) =>
        objectId < ViewObjects && _exitEndedAt is { } ended && now - ended[objectId] < HandoverAnswerTimeout;

    /// <summary>The counts of the exits line, kept from the first exit under wide.</summary>
    private int[] ExitWindow(DateTimeOffset now) => _exitWindow ?? OpenExitWindow(now);

    /// <summary>The counts of the exits line, made at the first exit under wide; the first line 30 s after it.</summary>
    private int[] OpenExitWindow(DateTimeOffset now)
    {
        _nextExitsLog = now + TrafficLogInterval;
        return _exitWindow = new int[ArenaBattleCodec.RoleCount * ExitColumns];
    }

    /// <summary>Every 30 s under wide (written after the match lock with the authority lines).</summary>
    private void ExitsLine(DateTimeOffset now)
    {
        if (_exitWindow is not { } window || now < _nextExitsLog)
            return;
        _nextExitsLog = now + TrafficLogInterval;
        var seats = Enumerable.Range(0, ArenaBattleCodec.RoleCount)
            .Where(seat => Enumerable.Range(0, ExitColumns).Any(column => window[seat * ExitColumns + column] != 0)).ToList();
        if (seats.Count == 0)
            return;
        AuthorityLine("exits 30s (wide): asked/released/started/unanswered/dormant " + string.Join(", ", seats.Select(seat =>
            $"p{seat} {string.Join("/", Enumerable.Range(0, ExitColumns).Select(column => window[seat * ExitColumns + column]))}")));
        Array.Clear(window);
    }

    /// <summary>The heir of a group whose owner lets it go: the owner the broker would choose among the other holders.</summary>
    private int ExitHeir(ArenaNpcGroup group, int seat, DateTimeOffset now)
    {
        var others = (byte)(HolderMask(group) & ~(1 << seat));
        var heir = BrokerLive ? ChooseOwner(group, seat, now) : PreferredOwner(group, NoOwner, now, out _);
        if (Holds(others, heir) && UsableSeat(heir))
            return heir;
        var (x, z) = LeaderPlace(group);
        return PopulatedSeats(-1).Select(item => item.Participant).Where(participant => !_gone[participant] && Holds(others, participant) && !Silent(participant, now))
            .OrderBy(participant => _down[participant] ? 1 : 0).ThenBy(participant => Square(_positions[participant], x, z))
            .ThenBy(participant => participant).FirstOrDefault(NoOwner);
    }

    /// <summary>The heir that takes a role whose owner let it go (C2S 7) or that is taken over.</summary>
    private int HeldHeir(ushort role, int releaser, int heir, bool bound)
    {
        var holders = RoleHolderMask(role);
        bool Takes(int participant) => participant >= 0 && participant != releaser && Holds(holders, participant) &&
            _seats[participant] is { Populated: true, Connected: true } && ViewOf(participant).TryLocal(role, out _) &&
            (!bound || NpcBound(participant, role));
        if (Takes(heir))
            return heir;
        var other = bound ? HolderFallback(role, releaser) : FallbackOwner(role, releaser);
        return Takes(other) ? other : NoOwner;
    }

    /// <summary>The heir of the group's handover when a seat leaves the battle, among the holders.</summary>
    private int HolderHeir(ArenaNpcGroup group, int leaving, int heir)
    {
        var holders = HolderMask(group);
        if (heir != leaving && Holds(holders, heir))
            return heir;
        return PopulatedSeats(leaving).Select(item => item.Participant).Where(participant => Holds(holders, participant))
            .OrderBy(participant => _down[participant] ? 1 : 0)
            .ThenBy(participant => Square(_positions[participant], _positions[leaving].X, _positions[leaving].Z))
            .ThenBy(participant => participant).FirstOrDefault(NoOwner);
    }

    /// <summary>
    /// C2S 8 of a role in a handover before an exit: the third refusal ends it; true when it ended, so the refusal is not sent again.
    /// </summary>
    private bool ExitRefused(int participant, ushort role, DateTimeOffset now)
    {
        if (!ArenaNpcField.IsNpcRole(role) || !ExitOf(role) || _npcOwner[role] != participant)
            return false;
        if (++_exitRefused![role] < ExitRefusals)
            return false;
        EndExit(role, participant, now, grant: false);
        return true;
    }

    /// <summary>
    /// A handover before an exit without an answer for <see cref="HandoverAnswerTimeout"/>: it ends, the owner keeps the role and is
    /// granted it again; true for such a role.
    /// </summary>
    private bool ExitStalled(ushort role, int owner, DateTimeOffset now)
    {
        if (!ExitOf(role))
            return false;
        if (owner >= 0 && _seats[owner] is { Populated: true, Connected: true })
            EndExit(role, owner, now, grant: true);
        else
        {
            _transferTo[role] = NoOwner;
            _handoverAt[role] = default;
            _handoverSends[role] = 0;
        }
        return true;
    }

    private void EndExit(ushort role, int owner, DateTimeOffset now, bool grant)
    {
        _transferTo[role] = NoOwner;
        _handoverAt[role] = default;
        _handoverSends[role] = 0;
        _exitHandover![role] = false;
        _exitRefused![role] = 0;
        _handoverRetries.Remove((owner, role));
        if (_npcs.ObjectOf(role) is { } objectId && objectId < ViewObjects)
            (_exitEndedAt ??= new DateTimeOffset[ViewObjects])[objectId] = now;
        if (grant)
            _exitGrants.Add((role, owner));
        _exitsEnded++;
        if (owner is >= 0 and < ArenaBattleCodec.RoleCount)
            ExitWindow(now)[owner * ExitColumns + ExitUnanswered]++;
    }

    /// <summary>
    /// The handovers before an exit started since the last tick (S2C 30, in packets of 40) and the grants again (S2C 31, then 43); the
    /// exits line when its 30 s are up.
    /// </summary>
    private void FlushExits(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        ExitsLine(now);
        if (_exitStarts.Count > 0)
        {
            foreach (var owner in _exitStarts.Select(item => item.Owner).Distinct().ToList())
            {
                if (_seats[owner] is not { Populated: true, Connected: true } seat)
                    continue;
                var view = ViewOf(owner);
                var packets = new List<byte[]>();
                foreach (var chunk in _exitStarts.Where(item => item.Owner == owner && _npcOwner[item.Role] == owner &&
                             _transferTo[item.Role] == item.Heir && view.TryLocal(item.Role, out _)).Chunk(HandoversPerPacket))
                {
                    var events = new ArenaBattleCodec.Events();
                    foreach (var (role, _, heir) in chunk)
                        if (view.TryLocal(role, out var local))
                        {
                            ArenaBattleCodec.Handover(events, (byte)heir, local);
                            NoteProbe(owner, role, now);
                        }
                    packets.Add(events.Build(seat.Sequence));
                }
                if (packets.Count > 0)
                    Queue(outbound, owner, packets);
            }
            _exitStarts.Clear();
        }
        if (_exitGrants.Count == 0)
            return;
        foreach (var owner in _exitGrants.Select(item => item.Owner).Distinct().ToList())
        {
            if (_seats[owner] is not { Populated: true, Connected: true } seat)
                continue;
            var view = ViewOf(owner);
            var packets = new List<byte[]>();
            foreach (var chunk in _exitGrants.Where(item => item.Owner == owner && _npcOwner[item.Role] == owner)
                         .Select(item => item.Role).Where(role => view.TryLocal(role, out _)).Chunk(HandoversPerPacket))
            {
                var events = new ArenaBattleCodec.Events();
                foreach (var role in chunk)
                    if (view.TryLocal(role, out var local))
                        ArenaBattleCodec.Authorize(events, local);
                packets.Add(events.Build(seat.Sequence));
            }
            if (packets.Count > 0)
            {
                packets.Add(ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(seat.Sequence));
                Queue(outbound, owner, packets);
            }
        }
        _exitGrants.Clear();
    }

    internal void EngagedHook(ushort objectId, int participant, DateTimeOffset at)
    {
        lock (_gate)
            if (_npcs.Present().FirstOrDefault(item => item.Object.ObjectId == objectId) is { } group)
                foreach (var role in RolesOf(group))
                    _engagedAt[role * ArenaBattleCodec.RoleCount + participant] = at;
    }

    internal (int Started, int Ended, int Dormant) ExitsHook()
    {
        lock (_gate)
            return (_exitsStarted, _exitsEnded, _exitsDormant);
    }
}
