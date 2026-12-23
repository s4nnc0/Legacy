using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    public const int FlushPullEvent = 73;
    public const int FlushAnswerEvent = 37;
    public static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan FlushPullLogInterval = TimeSpan.FromSeconds(30);

    private readonly bool[] _watched = new bool[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _lastPull = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly int[] _pulls = new int[ArenaBattleCodec.RoleCount];
    private readonly long[] _answersBase = new long[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _nextPullLine = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private DateTimeOffset _nextWatch;

    /// <summary>S2C 73: the id alone (7 bits).</summary>
    public static ArenaBattleCodec.Events FlushPull(ArenaBattleCodec.Events events) => events.Add((FlushPullEvent, 7));

    /// <summary>Report, before its relays are queued: S2C 73 to every other watched seat that has been silent.</summary>
    private void AddFlushPulls(int reporter, Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        if (_lagOptions.FlushPull != FlushPullMode.Watched) return;
        if (now >= _nextWatch)
        {
            _nextWatch = now + WatchInterval;
            ComputeWatched();
        }
        var period = TimeSpan.FromMilliseconds(_lagOptions.FlushPullMs);
        for (var x = 0; x < ArenaBattleCodec.RoleCount; x++)
        {
            if (x == reporter || !_watched[x] || _seats[x] is not { Populated: true, Connected: true }) continue;
            var heard = _links[x]?.LastArrival ?? default;
            if (now - heard < period || now - _lastPull[x] < period) continue;
            FlushPull(RelayTo(relays, x));
            _lastPull[x] = now;
            _pulls[x]++;
        }
    }

    /// <summary>Which seats own a living NPC role or their standing lieutenant near another living player.</summary>
    private void ComputeWatched()
    {
        Array.Clear(_watched);
        for (int role = CampaignNpcPlanner.FirstNpcRole; role < LagRoleSlots; role++)
        {
            var owner = _npcOwner[role];
            if (owner is < 0 or >= ArenaBattleCodec.RoleCount || _watched[owner] || !_npcPlaced[role]) continue;
            if (IsLieutenantSlot(role))
            {
                var master = MasterOfId(role);
                if (master != owner || !_ltPresent[master] || _ltDown[master]) continue;
            }
            else if (_npcs.HealthAt(role) == 0) continue;
            var (x, z) = (_npcPlaces[role].X / 50, _npcPlaces[role].Z / 50);
            for (var y = 0; y < ArenaBattleCodec.RoleCount; y++)
            {
                if (y == owner || _seats[y] is not { Populated: true, Connected: true } || _down[y] || _gone[y]) continue;
                if (Square(_positions[y], x, z) > (long)EnemyWatch * EnemyWatch) continue;
                _watched[owner] = true;
                break;
            }
        }
    }

    /// <summary>The pulls sent to the seat and its C2S 37 since the last take.</summary>
    private (int Pulls, long Answers) TakeFlushPullCounts(int p)
    {
        var answers = _traffic[p, FlushAnswerEvent] - _answersBase[p];
        var pulls = _pulls[p];
        _pulls[p] = 0;
        _answersBase[p] = _traffic[p, FlushAnswerEvent];
        return (pulls, answers);
    }

    /// <summary>Without the ledger: one line per seat every 30 s while the pull is on.</summary>
    private void FlushPullLine(int p, DateTimeOffset now)
    {
        if (_lagOptions.FlushPull != FlushPullMode.Watched || now < _nextPullLine[p]) return;
        _nextPullLine[p] = now + FlushPullLogInterval;
        var (pulls, answers) = TakeFlushPullCounts(p);
        AuthorityLine($"p{p} flush pull (S2C 73, every {_lagOptions.FlushPullMs} ms at most) | pulls {pulls} answers {answers} (C2S 37) | " +
            $"watched {(_watched[p] ? "yes" : "no")}");
    }
}
