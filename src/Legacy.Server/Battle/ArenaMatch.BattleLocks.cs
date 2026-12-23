using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="BattleLocksTestingRule"/>: the work a match does inside its lock for every class-65 report.</summary>
public sealed partial class ArenaMatch
{
    private static BattleLocksTestingRule _battleLocksRule = BattleLocksTestingRule.Legacy;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseBattleLocksRule(BattleLocksTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleLocks has an unknown value ({(int)rule}).");
        _battleLocksRule = rule;
    }

    public static BattleLocksTestingRule BattleLocksRule => _battleLocksRule;

    private readonly BattleLocksTestingRule _battleLocks = _battleLocksRule;

    private bool LeanLocks => _battleLocks == BattleLocksTestingRule.Lean;

    /// <summary>The start line's account of the rule; under lean it names the push hold of PushArming.cs (HoldsPushes).</summary>
    internal static string BattleLocksDescription(BattleLocksTestingRule rule) => rule == BattleLocksTestingRule.Lean
        ? "a report's, tick's, population's and leave's log lines are written in their order once the match lock is released; " +
          "relay lists are kept per seat, their bodies in fields of up to 32 bits and S2C 68 in a head slot; the populated seats " +
          "come from a list rebuilt when a seat changes; an ignored scene hit spends one hit trace line; a populated seat's pushes " +
          "wait until its first report, which sends them first, in their order, as under pushArming report (one line per arming)"
        : "log lines are written under the match lock and the process-wide console lock; relay lists are new for every report, " +
          "a body is encoded as npcAuthority.relay says and S2C 68 is inserted at the head; every NPC event walks the seats with a " +
          "new enumerator; an ignored scene hit spends two hit trace lines";

    /// <summary>Under lean the lines of this thread wait until the scope ends; under legacy the scope does nothing.</summary>
    private HeldConsoleLines.Scope HoldLines() => HeldConsoleLines.Hold(LeanLocks);

    /// <summary>The relay lists of one report: one lean list per recipient seat, kept by the match between reports.</summary>
    private sealed class LeanRelayMap : Dictionary<int, ArenaBattleCodec.Events>
    {
        private readonly ArenaBattleCodec.Events?[] _pool = new ArenaBattleCodec.Events?[ArenaBattleCodec.RoleCount];

        public LeanRelayMap() : base(ArenaBattleCodec.RoleCount)
        {
        }

        public LeanRelayMap Begin()
        {
            Clear();
            return this;
        }

        /// <summary>The seat's list, empty; a participant outside the seats gets a new lean list.</summary>
        public ArenaBattleCodec.Events Fresh(int participant)
        {
            if (participant is < 0 or >= ArenaBattleCodec.RoleCount)
                return new ArenaBattleCodec.Events(lean: true);
            var events = _pool[participant] ??= new ArenaBattleCodec.Events(lean: true);
            events.Reset();
            return events;
        }
    }

    private LeanRelayMap? _leanRelays;
    private readonly byte[][] _onePacket = new byte[1][];

    /// <summary>The relays of a report: a new dictionary (legacy) or the match's lists, emptied (lean; under the match lock).</summary>
    private Dictionary<int, ArenaBattleCodec.Events> RelayMap() =>
        LeanLocks ? (_leanRelays ??= new LeanRelayMap()).Begin() : new Dictionary<int, ArenaBattleCodec.Events>();

    /// <summary>S2C 68 of the reporter before every non-empty relay of the report, in its head slot (lean lists only).</summary>
    private static void PrependClocksLean(Dictionary<int, ArenaBattleCodec.Events> relays, int participant, (uint Frame, uint Time) clock)
    {
        foreach (var relay in relays.Values)
            if (relay.Count > 0)
                relay.PrependClock(participant, clock.Frame, clock.Time);
    }

    /// <summary>A lean relay list as one packet to its seat: Queue's own checks and hold, without a new array per packet.</summary>
    private void QueueLean(Dictionary<long, List<byte[]>> outbound, int participant, ArenaBattleCodec.Events events)
    {
        if (events.Count == 0 || _seats[participant] is not { Connected: true } seat) return;
        _onePacket[0] = events.Build(seat.Sequence);
        try
        {
            Queue(outbound, participant, _onePacket);
        }
        finally
        {
            _onePacket[0] = null!;
        }
    }

    /// <summary>Counts every change of a seat that decides whether it is in the populated list.</summary>
    private sealed class SeatRoster
    {
        public int Version;
    }

    private readonly SeatRoster _roster = new();
    private readonly Seat?[] _seatCache = new Seat?[ArenaBattleCodec.RoleCount];
    private int _seatCacheCount;
    private int _seatCacheVersion = -1;
    private int _seatCacheRebuilds;

    /// <summary>The roster a new seat reports its changes to (lean), else none.</summary>
    private SeatRoster? RosterForSeat => LeanLocks ? _roster : null;

    /// <summary>The populated, connected seats but <paramref name="except"/>, in seat order (PopulatedSeats' sequence).</summary>
    private SeatsView SeatsExcept(int except) => new(this, except);

    private void RefreshSeatCache()
    {
        if (_seatCacheVersion == _roster.Version)
            return;
        var count = 0;
        foreach (var seat in _seats)
            if (seat is { Populated: true, Connected: true })
                _seatCache[count++] = seat;
        Array.Clear(_seatCache, count, _seatCache.Length - count);
        _seatCacheCount = count;
        _seatCacheVersion = _roster.Version;
        _seatCacheRebuilds++;
    }

    private readonly struct SeatsView(ArenaMatch match, int except)
    {
        public SeatsEnumerator GetEnumerator() => new(match, except);
    }

    /// <summary>Legacy: PopulatedSeats' own enumerator.</summary>
    private struct SeatsEnumerator : IDisposable
    {
        private readonly Seat?[]? _cache;
        private readonly int _count;
        private readonly int _except;
        private readonly IEnumerator<Seat>? _legacy;
        private int _index;

        public SeatsEnumerator(ArenaMatch match, int except)
        {
            _except = except;
            _index = -1;
            Current = null!;
            if (match.LeanLocks)
            {
                match.RefreshSeatCache();
                _cache = match._seatCache;
                _count = match._seatCacheCount;
                _legacy = null;
            }
            else
            {
                _cache = null;
                _count = 0;
                _legacy = match.PopulatedSeats(except).GetEnumerator();
            }
        }

        public Seat Current { get; private set; }

        public bool MoveNext()
        {
            if (_legacy is not null)
            {
                if (!_legacy.MoveNext())
                    return false;
                Current = _legacy.Current;
                return true;
            }
            while (++_index < _count)
            {
                var seat = _cache![_index]!;
                if (seat.Participant == _except)
                    continue;
                Current = seat;
                return true;
            }
            return false;
        }

        public readonly void Dispose() => _legacy?.Dispose();
    }

    private bool SceneHitTraced() => LeanLocks ? HitTraced : _hitTrace++ < 200;

    internal static Action<ArenaMatch>? CreatedHook { get; set; }
}
