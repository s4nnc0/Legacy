using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static NpcAuthorityOptions _authority = new();

    /// <summary>The NPC authority of every match (set once at start).</summary>
    public static void UseNpcAuthority(NpcAuthorityOptions options) =>
        _authority = UseLagSwitches(options ?? throw new ArgumentNullException(nameof(options)));

    public static NpcAuthorityOptions NpcAuthority => _authority;

    private static bool BrokerLive => _authority.Broker == NpcBrokerMode.Live;
    private static bool BrokerOn => _authority.Broker != NpcBrokerMode.Legacy;

    // Thresholds, in authored units (1 authored = 100 world units) unless named otherwise.
    /// <summary>A field unit strikes a target under 2000 world units: a nearer enemy may take a group.</summary>
    public const int AttackRange = 20;
    public const int KeepAttackRange = 24;
    /// <summary>A living enemy this near keeps a group from a friend of its team.</summary>
    public const int EnemyWatch = 60;
    public const int CustodyNear = 30;
    /// <summary>A challenger must stand this far outside every base cell; an owner loses a field group this far inside.</summary>
    public const int BaseCellMargin = 3;
    /// <summary>An attack start this near a group member, in action units.</summary>
    public const int SwingReach = 400;
    public static readonly TimeSpan FriendGuard = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan SwingConfirm = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan ClaimDwell = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan CustodyDwell = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan FlipBackGuard = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan CustodyHold = TimeSpan.FromSeconds(10);
    public const int FlipBudget = 3;
    public static readonly TimeSpan FlipBudgetWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ClaimSafeWait = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan CustodySafeWait = TimeSpan.FromSeconds(3);
    /// <summary>An attack motion this recent is still playing (a 12-frame batch and a margin).</summary>
    public static readonly TimeSpan ActionFresh = TimeSpan.FromMilliseconds(400);
    public const int RolesPerTick = 40;
    public const int RolesPerHeirPerTick = 20;
    public static readonly TimeSpan StaleDedupe = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan StaleSilence = TimeSpan.FromSeconds(1);

    private enum Activity : byte { None, Decided, Swing, Request }

    private readonly DateTimeOffset[] _activeAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _strongAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _silentAskAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _askAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _lastRelayedAt = new DateTimeOffset[NpcIds.Capacity];
    private readonly byte[] _lastMotion = new byte[NpcIds.Capacity];
    private readonly DateTimeOffset[] _lastMotionAt = new DateTimeOffset[NpcIds.Capacity];
    private readonly bool[] _motionKnown = new bool[NpcIds.Capacity];

    /// <summary>What a group (by its object) remembers of its owners.</summary>
    private sealed class GroupAuthority
    {
        public int PreviousOwner = NoOwner;
        public DateTimeOffset MovedAt;
        public int Moves;
        public DateTimeOffset MovesSince;
        public DateTimeOffset EnemyNearAt;
        public int WantHeir = NoOwner;
        public int WantPriority;
        public string WantReason = "";
        public DateTimeOffset WantSince;
        public DateTimeOffset ReadySince;
        public DateTimeOffset SeenAt;
        public int LegacyEpoch = -1;
        public int ShadowEpoch = -1;
    }

    /// <summary>Counts once per group per 30-s log window (the broker evaluates groups several times a second).</summary>
    private int _authorityEpoch;

    /// <summary>The roles the reporter of the report being applied released in it (C2S 7).</summary>
    private readonly bool[] _releasedInReport = new bool[NpcIds.Capacity];
    private bool _anyReleasedInReport;

    private readonly Dictionary<ushort, GroupAuthority> _groupAuthority = [];

    private GroupAuthority AuthorityOf(ArenaNpcGroup group)
    {
        if (!_groupAuthority.TryGetValue(group.Object.ObjectId, out var state))
            _groupAuthority[group.Object.ObjectId] = state = new GroupAuthority();
        return state;
    }

    /// <summary>Counters of the broker, written every 30 s.</summary>
    private sealed class AuthorityCounters
    {
        public readonly int[] Moves = new int[4];
        public int Roles, MaxPerTick, MaxPerHeir, ToFriend, ToFriendEnemyNear, FlipBacks;
        public int BlockedHold, BlockedFlipBack, BlockedBudget, BlockedCustodyHold, CapDeferred;
        public int SafeWaited, SafeWaitSumMs, SafeWaitMaxMs;
        public readonly int[] Released = new int[4];
        public int StaleMoved, StaleRelaying, StaleFriendly, StaleDuplicate, StalePvp;
        public int SwingConfirmed, SwingUnconfirmed, LegacyWould, LegacyWouldNearer, Answers, AnswerSumMs, AnswerMaxMs, Refusals;
        public int AnswersLate, Resends, Takeovers;

        public void Clear()
        {
            Array.Clear(Moves);
            Array.Clear(Released);
            Roles = MaxPerTick = MaxPerHeir = ToFriend = ToFriendEnemyNear = FlipBacks = 0;
            BlockedHold = BlockedFlipBack = BlockedBudget = BlockedCustodyHold = CapDeferred = 0;
            SafeWaited = SafeWaitSumMs = SafeWaitMaxMs = 0;
            StaleMoved = StaleRelaying = StaleFriendly = StaleDuplicate = StalePvp = 0;
            SwingConfirmed = SwingUnconfirmed = LegacyWould = LegacyWouldNearer = Answers = AnswerSumMs = AnswerMaxMs = Refusals = 0;
            AnswersLate = Resends = Takeovers = 0;
        }
    }

    private readonly AuthorityCounters _authorityCounters = new();
    private DateTimeOffset _nextAuthorityLog;
    private DateTimeOffset _authorityLogWindow;
    private int _authorityLogLines;

    // Lines are queued while the match lock is held and written by Tick after it is released (ConsoleLog takes a global lock).
    private readonly List<string> _authorityLines = [];
    private int _authorityLinesDropped;
    private const int AuthorityLineLimit = 256;

    private void AuthorityLine(string line)
    {
        if (_authorityLines.Count >= AuthorityLineLimit)
        {
            _authorityLinesDropped++;
            return;
        }
        _authorityLines.Add($"Arena match {Id}: {line}");
    }

    /// <summary>At most 60 transfer lines a minute per match.</summary>
    private bool TransferLineAllowed(DateTimeOffset now)
    {
        if (now - _authorityLogWindow >= TimeSpan.FromMinutes(1))
        {
            _authorityLogWindow = now;
            _authorityLogLines = 0;
        }
        return _authorityLogLines++ < 60;
    }

    /// <summary>The queued lines (taken under the match lock).</summary>
    private string[] TakeAuthorityLines()
    {
        if (_authorityLines.Count == 0 && _authorityLinesDropped == 0)
            return [];
        if (_authorityLinesDropped > 0)
            _authorityLines.Add($"Arena match {Id}: {_authorityLinesDropped} authority line(s) dropped (more than {AuthorityLineLimit} between ticks).");
        _authorityLinesDropped = 0;
        var lines = _authorityLines.ToArray();
        _authorityLines.Clear();
        return lines;
    }

    private static void WriteAuthorityLines(string[] lines)
    {
        foreach (var line in lines)
            ConsoleLog.Info(line);
    }

    /// <summary>The living members of a group.</summary>
    private IEnumerable<ushort> LivingRoles(ArenaNpcGroup group) => RolesOf(group).Where(role => _npcs.HealthOf(role) > 0);

    /// <summary>The squared distance (authored units) from a player to the nearest living placed member, else the group's home.</summary>
    private long GroupDistance(int participant, ArenaNpcGroup group)
    {
        var best = long.MaxValue;
        foreach (var role in LivingRoles(group))
            if (_npcPlaced[role])
                best = Math.Min(best, Square(_positions[participant], _npcPlaces[role].X / 50, _npcPlaces[role].Z / 50));
        return best == long.MaxValue ? Square(_positions[participant], group.Object.X, group.Object.Z) : best;
    }

    private DateTimeOffset GroupActive(ArenaNpcGroup group, int participant, DateTimeOffset[] times)
    {
        var last = DateTimeOffset.MinValue;
        foreach (var role in RolesOf(group))
            if (times[role * ArenaBattleCodec.RoleCount + participant] is var at && at > last)
                last = at;
        return last;
    }

    /// <summary>A player fights a group (a decided hit, a confirmed swing or a C2S 30): every living member records it.</summary>
    private void NoteActive(ushort role, int participant, Activity kind, DateTimeOffset now, bool silent = false)
    {
        if (!ArenaNpcField.IsNpcRole(role) || participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        foreach (var member in _npcs.RolesOfGroupOf(role).Append(role))
        {
            if (member == 0) continue;
            var index = member * ArenaBattleCodec.RoleCount + participant;
            _activeAt[index] = now;
            if (kind is Activity.Decided or Activity.Request) _strongAt[index] = now;
            if (silent) _silentAskAt[index] = now;
        }
        if (BrokerLive && _npcOwner[role] != participant && _transferTo[role] < 0)
            _nextOwnershipCheck = now;
    }

    /// <summary>
    /// The seat that decides a role's hits in the report being applied: its owner, or the reporter that released it in it.
    /// </summary>
    private int DeciderOf(ushort role, int reporter) => _releasedInReport[role] ? reporter : _npcOwner[role];

    private void ClearReleasedInReport()
    {
        if (!_anyReleasedInReport) return;
        Array.Clear(_releasedInReport);
        _anyReleasedInReport = false;
    }

    private void ResetAuthority(ushort role)
    {
        var start = role * ArenaBattleCodec.RoleCount;
        Array.Clear(_activeAt, start, ArenaBattleCodec.RoleCount);
        Array.Clear(_strongAt, start, ArenaBattleCodec.RoleCount);
        Array.Clear(_silentAskAt, start, ArenaBattleCodec.RoleCount);
        Array.Clear(_askAt, start, ArenaBattleCodec.RoleCount);
        _lastRelayedAt[role] = default;
        _lastMotion[role] = 0;
        _lastMotionAt[role] = default;
        _motionKnown[role] = false;
    }

    private void ForgetAuthorityOf(int participant)
    {
        for (var role = 0; role < _lastRelayedAt.Length; role++)
        {
            _activeAt[role * ArenaBattleCodec.RoleCount + participant] = default;
            _strongAt[role * ArenaBattleCodec.RoleCount + participant] = default;
            _silentAskAt[role * ArenaBattleCodec.RoleCount + participant] = default;
        }
    }

    /// <summary>An owner's report of one of its NPC roles was relayed (C2S 10/11/12/25/15).</summary>
    private void NoteRelayed(ushort role, DateTimeOffset now) { LedgerRelayed(role, now); _lastRelayedAt[role] = now; }

    /// <summary>The owner's action report of an NPC role: the motion it plays now.</summary>
    private void NoteNpcMotion(int participant, ushort role, ClientActionEvent action, DateTimeOffset now)
    {
        if (!ArenaNpcField.IsNpcRole(role) || DeciderOf(role, participant) != participant)
            return;
        if (_links[participant] is { } link && _motionKnown[role] &&
            (action.EventId == 11 && action.PreviousMotion != _lastMotion[role] ||
             action.EventId == 12 && action.Motion != _lastMotion[role]))
            link.LostMotion++;
        _lastMotion[role] = action.Motion;
        _lastMotionAt[role] = now;
        _motionKnown[role] = true;
        LedgerMotion(participant, role, action, now);
    }
}
