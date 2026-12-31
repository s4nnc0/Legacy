using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// <see cref="SilentOwnerTestingRule.HandOver"/>: the NPC groups of a seat whose client has gone silent while its connection stays open go
/// to the seats that still report.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>Without a class-0x65 packet for this long a client counts as silent: 30 reports of 12 steps missed.</summary>
    public static readonly TimeSpan SilentLimit = TimeSpan.FromSeconds(6);

    /// <summary>A longer pause between two ticks of the match is this server's own, and no seat's silence.</summary>
    public static readonly TimeSpan SilentTickGap = TimeSpan.FromSeconds(1);

    /// <summary>At most this many lines of the rule a match, queued under the match lock and written after it.</summary>
    public const int SilentOwnerLines = 60;

    private const string SilentOwnerReason = "owner silent";

    /// <summary>The rule of every match created afterwards (testing.silentOwner, set once at start).</summary>
    public static void UseSilentOwnerRule(SilentOwnerTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.silentOwner must be keep or handOver.");
        SilentOwnerRule = rule;
    }

    public static SilentOwnerTestingRule SilentOwnerRule { get; private set; } = SilentOwnerTestingRule.Keep;

    /// <summary>The start line of testing.silentOwner; none under keep (the log).</summary>
    public static string? SilentOwnerStartLine(SilentOwnerTestingRule rule, NpcBrokerMode broker) => rule switch
    {
        SilentOwnerTestingRule.Keep => null,
        _ when broker != NpcBrokerMode.Live => $"Silent owners: {rule} (no effect: npcAuthority.broker is not live).",
        _ => $"Silent owners: {rule} (a client in a running battle without a report for {SilentLimit.TotalSeconds:0} s owns and gets " +
            $"no NPC group until it reports again; its groups go to the players that report, at most {RolesPerTick} roles a tick and " +
            $"{RolesPerHeirPerTick} an heir, without waiting for its C2S 7).",
    };

    private readonly SilentOwnerTestingRule _silentOwner = SilentOwnerRule;

    /// <summary>This match hands the groups of silent seats over: the rule is handOver and the broker decides the owners.</summary>
    private bool HandsOverSilent => _silentOwner == SilentOwnerTestingRule.HandOver && BrokerLive;

    /// <summary>When a class-0x65 packet of the seat last came, one the match could not use included.</summary>
    private readonly DateTimeOffset[] _heardAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    /// <summary>The seat is silent and its line is written; its roles taken since.</summary>
    private readonly bool[] _silentTold = new bool[ArenaBattleCodec.RoleCount];
    private readonly int[] _silentTaken = new int[ArenaBattleCodec.RoleCount];

    /// <summary>The roles taken this tick outside the broker's list, by heir: they count towards its bounds.</summary>
    private readonly int[] _silentStarted = new int[ArenaBattleCodec.RoleCount];

    private DateTimeOffset _silentTickAt;

    /// <summary>The end of the last pause of the match's own ticks: no silence is counted from before it.</summary>
    private DateTimeOffset _silentFloor;

    private bool _anySilent;
    private int _silentLines;

    /// <summary>The one question of the rule: the seat's client is silent, so it owns and inherits no NPC group now.</summary>
    private bool Silent(int participant, DateTimeOffset now)
    {
        if (!HandsOverSilent || !Quiet(participant, now))
            return false;
        for (var other = 0; other < ArenaBattleCodec.RoleCount; other++)
            if (other != participant && UsableSeat(other) && !Quiet(other, now))
                return true;
        return false;
    }

    /// <summary>The seat's client had to report and sent nothing for <see cref="SilentLimit"/>.</summary>
    private bool Quiet(int participant, DateTimeOffset now) =>
        Outcome is null && UsableSeat(participant) && !_down[participant] && now - SpokeAt(participant) >= SilentLimit;

    /// <summary>
    /// Since when the seat's silence counts: its last packet, not before its population, its last return from a fall or the match's own
    /// last pause.
    /// </summary>
    private DateTimeOffset SpokeAt(int participant) =>
        Max(Max(_heardAt[participant], _silentFloor), Max(_seats[participant]!.PopulatedAt, _reviveAt[participant]));

    /// <summary>An heir's place in an order of seats: a living seat, one that is down, a silent one.</summary>
    private int HeirRank(int participant) => Silent(participant, _clock()) ? 2 : _down[participant] ? 1 : 0;

    /// <summary>A class-0x65 packet of the seat came (under the match lock), whatever the match makes of it.</summary>
    private void HeardFrom(int participant, DateTimeOffset at)
    {
        if (!HandsOverSilent || participant is < 0 or >= ArenaBattleCodec.RoleCount || at <= _heardAt[participant])
            return;
        if (_silentTold[participant])
        {
            _silentTold[participant] = false;
            SilentLine($"p{participant} reports again after {(at - SpokeAt(participant)).TotalSeconds:0.0} s: {_silentTaken[participant]} NPC role(s) " +
                $"went to the other players, {OwnedMembers(participant)} stayed.");
        }
        _heardAt[participant] = at;
    }

    /// <summary>
    /// At the head of the ownership work of a tick: a pause of the match's own ticks ends every count, and a seat that became silent gets
    /// its line and an ownership pass in this tick.
    /// </summary>
    private void SilentTick(DateTimeOffset now)
    {
        if (now - _silentTickAt > SilentTickGap)
            _silentFloor = now;
        _silentTickAt = now;
        _anySilent = false;
        Array.Clear(_silentStarted);
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (!Silent(participant, now))
            {
                _silentTold[participant] = false;
                continue;
            }
            _anySilent = true;
            if (_silentTold[participant])
                continue;
            _silentTold[participant] = true;
            _silentTaken[participant] = 0;
            _nextOwnershipCheck = now;
            SilentLine($"p{participant} has not reported for {(now - SpokeAt(participant)).TotalSeconds:0.0} s: its groups ({OwnedMembers(participant)} NPC " +
                "role(s)) go to the players that report.");
        }
    }

    /// <summary>The broker's look at one present group before its own rules.</summary>
    private bool SilentMembersFollow(ArenaNpcGroup group, int owner, IReadOnlyList<int> living, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (!_anySilent || Silent(owner, now) || !UsableSeat(owner) || !Holds(HolderMask(group), owner))
            return false;
        var kept = RolesOf(group).Where(role => _npcOwner[role] != owner && Silent(_npcOwner[role], now)).ToList();
        if (kept.Count == 0)
            return false;
        if (_silentStarted.Sum() + kept.Count > RolesPerTick || _silentStarted[owner] + kept.Count > RolesPerHeirPerTick)
        {
            // Full: the next tick looks again, not the next pass.
            _nextOwnershipCheck = now;
            return false;
        }
        _silentStarted[owner] += kept.Count;
        TakeFromSilent(group, now);
        AdoptOrphan(group, living, now, outbound, owner, "had members of a silent player");
        return true;
    }

    /// <summary>The roles taken before the broker's list this tick, into its count of a tick and of each heir.</summary>
    private int SilentStarted(Dictionary<int, int> perHeir)
    {
        var started = 0;
        if (_anySilent)
            for (var heir = 0; heir < _silentStarted.Length; heir++)
                if (_silentStarted[heir] is > 0 and var roles)
                {
                    perHeir[heir] = roles;
                    started += roles;
                }
        return started;
    }

    /// <summary>
    /// Right before a group is taken from a silent owner: its roles are counted, and a handover it never answered ends here.
    /// </summary>
    private void TakeFromSilent(ArenaNpcGroup group, DateTimeOffset now)
    {
        foreach (var role in RolesOf(group))
        {
            var owner = _npcOwner[role];
            if (!Silent(owner, now))
                continue;
            _silentTaken[owner]++;
            _handoverAt[role] = default;
            _handoverSends[role] = 0;
        }
    }

    /// <summary>The members of the NPC groups the seat owns (its lieutenant is in no group).</summary>
    private int OwnedMembers(int participant)
    {
        var count = 0;
        for (var role = (int)CampaignNpcPlanner.FirstNpcRole; role < _npcOwner.Length; role++)
            if (_npcOwner[role] == participant && _npcs.ObjectOf((ushort)role) is not null)
                count++;
        return count;
    }

    private void SilentLine(string line)
    {
        if (_silentLines++ < SilentOwnerLines)
            AuthorityLine("silent owner: " + line);
    }
}
