using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The ids the ledger keeps a goal, a path and a speed for: the world's (<see cref="NpcIds.Capacity"/>).</summary>
    private int LagRoleSlots => _npcOwner.Length;

    public const int LagGapBucketMs = 25;
    public const int LagGapBuckets = 41;
    public const int LagSpanBuckets = 16;
    public const int CatchUpSpan = 14;
    public const int RelayGapBucketMs = 10;
    public const int RelayGapBuckets = 301;
    public static readonly TimeSpan RelayGapLimit = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan LagEngagedWindow = TimeSpan.FromSeconds(3);
    public const int RelayClassLieutenant = 0, RelayClassEngaged = 1, RelayClassIdle = 2, RelayClasses = 3;
    public const int EventClassOwn = 0, EventClassNpc = 1, EventClassLieutenant = 2, EventClassOther = 3;

    /// <summary>The filler's room: 0x1B7 bytes at 69 bits a role.</summary>
    public const int FillRoomBytes = 0x1B7, FillRoleBits = 69;

    /// <summary>The filler writes at most 0x80 roles.</summary>
    public const int FillRoleCap = 0x80;

    /// <summary>A copy's goal is reached 600 world before it.</summary>
    public const int CopyStopWorld = 600;
    public const int StopBuckets = 5;
    private static readonly int[] StopBucketLimits = [75, 175, 400, 700];
    public const int StopCellLeaderNear = 0, StopCellLeaderFar = 1, StopCellMemberNear = 2, StopCellMemberFar = 3,
        StopCellLieutenant = 4, StopCells = 7;
    private static readonly string[] StopCellNames = ["lead/near", "lead/far", "member/near", "member/far", "lt Attack", "lt Capture", "lt Wait"];

    /// <summary>A goal this near a player (authored units) is "near a player".</summary>
    public const int NearGoalAuthored = 3;

    public const int SpeedBucketWorld = 50;
    public const int SpeedBuckets = 41;
    private const double SpeedWeight = 0.25;
    private const int PathUnitWorldScale = 8;

    private readonly NpcAuthorityOptions _lagOptions = _authority;
    private readonly LagLedger? _ledger = _authority.Ledger == NpcLedgerMode.On ? new LagLedger() : null;

    private sealed class LagSeat
    {
        public readonly int[] Gaps = new int[LagGapBuckets];
        public int GapSamples, GapMaxMs;
        public readonly int[] Spans = new int[LagSpanBuckets];
        public int SpanPackets, CatchUps;
        public readonly int[] RelayGaps = new int[RelayClasses * RelayGapBuckets];
        public readonly int[] RelaySamples = new int[RelayClasses];
        public readonly int[] RelayMaxMs = new int[RelayClasses];
        public readonly int[] Events = new int[4 * 4];
        public int Packets, Truncated, Collapsed;
        public readonly int[] Stops = new int[StopCells * StopBuckets];
        public readonly int[] StopSamples = new int[StopCells];
        public readonly long[] StopJump = new long[StopCells];
        public readonly long[] StopMaster = new long[StopCells];
        public readonly int[] Wait = new int[LagLedgerPackets.Log2Buckets];
        public readonly int[] Hold = new int[LagLedgerPackets.Log2Buckets];
        public readonly int[] Write = new int[LagLedgerPackets.Log2Buckets];
        public int WaitSamples, HoldSamples;
        public readonly LagWire Wire = new();

        public void Clear()
        {
            Array.Clear(Gaps);
            Array.Clear(Spans);
            Array.Clear(RelayGaps);
            Array.Clear(RelaySamples);
            Array.Clear(RelayMaxMs);
            Array.Clear(Events);
            Array.Clear(Stops);
            Array.Clear(StopSamples);
            Array.Clear(StopJump);
            Array.Clear(StopMaster);
            Array.Clear(Wait);
            Array.Clear(Hold);
            GapSamples = GapMaxMs = SpanPackets = CatchUps = Packets = Truncated = Collapsed = WaitSamples = HoldSamples = 0;
        }
    }

    private sealed class LagLedger
    {
        public readonly LagSeat[] Seats = Enumerable.Range(0, ArenaBattleCodec.RoleCount).Select(_ => new LagSeat()).ToArray();
        public readonly int[] GoalX = new int[NpcIds.Capacity];
        public readonly int[] GoalZ = new int[NpcIds.Capacity];
        public readonly bool[] HasGoal = new bool[NpcIds.Capacity];
        public readonly int[] PathX = new int[NpcIds.Capacity];
        public readonly int[] PathZ = new int[NpcIds.Capacity];
        public readonly DateTimeOffset[] PathAt = new DateTimeOffset[NpcIds.Capacity];
        public readonly double[] Speed = new double[NpcIds.Capacity];
        public readonly int[] SeenGeneration = new int[NpcIds.Capacity];
        public int Generation;
        public long LockedAt;
        public readonly int[] Scratch = new int[Math.Max(SpeedBuckets, LagGapBuckets)];
    }

    private static NpcAuthorityOptions UseLagSwitches(NpcAuthorityOptions options)
    {
        ArenaBattleCodec.UseChunkedRaw(options.Relay == RelayEncodingMode.Chunked);
        return options;
    }

    /// <summary>A reserved lieutenant row (<c>m = role − 120</c> with a companion row), never the range 120..127 as such.</summary>
    private bool IsLieutenantSlot(int role)
    {
        var master = MasterOfId(role);
        return master >= 0 && master < ArenaBattleCodec.RoleCount && _ltRow[master] is not null;
    }

    /// <summary>Report: the time the report reached the match (before its events are parsed).</summary>
    private long LedgerStamp() => _ledger is null ? 0 : LagLedgerPackets.Micros();

    /// <summary>Report, the first statement under the match lock: parse and lock wait.</summary>
    private void LedgerLocked(int participant, long start)
    {
        if (_ledger is not { } ledger || participant is < 0 or >= ArenaBattleCodec.RoleCount) return;
        var now = LagLedgerPackets.Micros();
        ledger.LockedAt = now;
        var seat = ledger.Seats[participant];
        seat.Wait[LagLedgerPackets.Log2Bucket(now - start)]++;
        seat.WaitSamples++;
    }

    /// <summary>Report, after the relay queue loop, still under the lock: the lock hold.</summary>
    private void LedgerBuilt(int participant, long start)
    {
        if (_ledger is not { } ledger || participant is < 0 or >= ArenaBattleCodec.RoleCount) return;
        var seat = ledger.Seats[participant];
        seat.Hold[LagLedgerPackets.Log2Bucket(LagLedgerPackets.Micros() - ledger.LockedAt)]++;
        seat.HoldSamples++;
    }

    /// <summary>Report's flush under on: each batch goes stamped with its seat's wire counters (true); off: false.</summary>
    private bool LedgerFlush(Dictionary<long, List<byte[]>> outbound)
    {
        if (_ledger is not { } ledger) return false;
        foreach (var (connection, packets) in outbound)
        {
            var wire = default(LagWire);
            for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
                if (_seats[p] is { } seat && seat.Session.ConnectionId == connection)
                {
                    wire = ledger.Seats[p].Wire;
                    break;
                }
            if (wire is null) ArenaBattleChannel.TrySend(connection, packets);
            else LagLedgerPackets.Send(connection, packets, wire);
        }
        return true;
    }

    /// <summary>ObservePacket: the time since the seat's last packet.</summary>
    private void LedgerGap(int participant, TimeSpan gap)
    {
        if (_ledger is not { } ledger || participant is < 0 or >= ArenaBattleCodec.RoleCount || gap < TimeSpan.Zero) return;
        var seat = ledger.Seats[participant];
        var ms = (int)Math.Min(int.MaxValue, gap.TotalMilliseconds);
        seat.Gaps[Math.Min(ms / LagGapBucketMs, LagGapBuckets - 1)]++;
        seat.GapSamples++;
        seat.GapMaxMs = Math.Max(seat.GapMaxMs, ms);
    }

    private static int EventSlot(int id) => id switch { 10 => 0, 11 => 1, 12 => 2, 25 => 3, _ => -1 };

    /// <summary>ObservePacket, at its end: catch-up span, events by role class, truncated and collapsed packets.</summary>
    private void LedgerPacket(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events, int preFill)
    {
        if (_ledger is not { } ledger || participant is < 0 or >= ArenaBattleCodec.RoleCount) return;
        var seat = ledger.Seats[participant];
        seat.Packets++;
        var generation = ++ledger.Generation;
        if (generation == 0)
        {
            Array.Clear(ledger.SeenGeneration);
            generation = ledger.Generation = 1;
        }
        var firstFrame = -1;
        var lastFrame = -1;
        var collapsed = false;
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            if (item.Id == 31)
            {
                var frame = (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 17);
                if (frame == FrameBits) continue;
                if (firstFrame < 0) firstFrame = frame;
                lastFrame = frame;
                continue;
            }
            var slot = EventSlot(item.Id);
            if (slot < 0) continue;
            var role = (int)RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
            var kind = role == 0 ? EventClassOwn
                : role >= LagRoleSlots || _npcOwner[role] != participant ? EventClassOther
                : IsLieutenantSlot(role) ? EventClassLieutenant : EventClassNpc;
            seat.Events[slot * 4 + kind]++;
            if (item.Id is 11 or 12 && role < LagRoleSlots)
            {
                if (ledger.SeenGeneration[role] == generation) collapsed = true;
                else ledger.SeenGeneration[role] = generation;
            }
        }
        if (firstFrame >= 0)
        {
            var span = (lastFrame - firstFrame) & FrameBits;
            seat.Spans[Math.Min(span, LagSpanBuckets - 1)]++;
            seat.SpanPackets++;
            if (span >= CatchUpSpan) seat.CatchUps++;
        }
        var trailing = 0;
        for (var index = events.Count - 1; index >= 0 && events[index].Id == 25; index--)
            trailing++;
        if (trailing > 0 && trailing >= FillRoles(preFill)) seat.Truncated++;
        if (collapsed) seat.Collapsed++;
    }

    /// <summary>The C2S 25 the filler writes after <paramref name="preFill"/> bytes: ⌊(0x1B7 − them) · 8 / 69⌋, at most 128.</summary>
    public static int FillRoles(int preFill) => Math.Clamp((FillRoomBytes - preFill) * 8 / FillRoleBits, 0, FillRoleCap);

    /// <summary>NoteRelayed, before the role's last relay time moves.</summary>
    private void LedgerRelayed(ushort role, DateTimeOffset now)
    {
        if (_ledger is not { } ledger || role >= LagRoleSlots) return;
        var last = _lastRelayedAt[role];
        if (last == default || now <= last || last < _ownerSince[role] || now - last > RelayGapLimit) return;
        var owner = _npcOwner[role];
        if (owner is < 0 or >= ArenaBattleCodec.RoleCount) return;
        var kind = RelayClassOf(role, owner, now);
        var seat = ledger.Seats[owner];
        var ms = (int)(now - last).TotalMilliseconds;
        seat.RelayGaps[kind * RelayGapBuckets + Math.Min(ms / RelayGapBucketMs, RelayGapBuckets - 1)]++;
        seat.RelaySamples[kind]++;
        seat.RelayMaxMs[kind] = Math.Max(seat.RelayMaxMs[kind], ms);
    }

    /// <summary>A reserved lieutenant row, else an NPC engaged by another seat, else an idle NPC.</summary>
    private int RelayClassOf(int role, int owner, DateTimeOffset now) =>
        IsLieutenantSlot(role) ? RelayClassLieutenant : Engaged(role, owner, now) ? RelayClassEngaged : RelayClassIdle;

    /// <summary>Another seat was active on the role within <see cref="LagEngagedWindow"/>.</summary>
    private bool Engaged(int role, int owner, DateTimeOffset now)
    {
        for (var p = 0; p < ArenaBattleCodec.RoleCount; p++)
            if (p != owner && _activeAt[role * ArenaBattleCodec.RoleCount + p] is var at && at != default && now - at <= LagEngagedWindow)
                return true;
        return false;
    }

    /// <summary>SyncReport, an owner's C2S 25 of an NPC role: its goal, and its walking speed while it walks.</summary>
    private void LedgerPath(ushort role, ReadOnlySpan<byte> payload, int bodyOffset, DateTimeOffset now)
    {
        if (_ledger is not { } ledger || role >= LagRoleSlots) return;
        var x = (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 7, 14);
        var z = (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 21, 14);
        ledger.GoalX[role] = (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 35, 14);
        ledger.GoalZ[role] = (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 49, 14);
        ledger.HasGoal[role] = true;
        if (ledger.PathAt[role] != default && _motionKnown[role] && _lastMotion[role] is >= 1 and <= 5)
        {
            var ms = (long)(now - ledger.PathAt[role]).TotalMilliseconds;
            if (ms is > 0 and <= 1000)
            {
                var world = Math.Sqrt((double)(x - ledger.PathX[role]) * (x - ledger.PathX[role]) +
                    (double)(z - ledger.PathZ[role]) * (z - ledger.PathZ[role])) * PathUnitWorldScale;
                var speed = world * 1000 / ms;
                ledger.Speed[role] = ledger.Speed[role] == 0 ? speed : ledger.Speed[role] * (1 - SpeedWeight) + speed * SpeedWeight;
            }
        }
        ledger.PathX[role] = x;
        ledger.PathZ[role] = z;
        ledger.PathAt[role] = now;
    }

    /// <summary>NoteNpcMotion, an owner's C2S 11 that ends a walk (1..5 → another motion): where the owner stopped.</summary>
    private void LedgerMotion(int participant, ushort role, ClientActionEvent action, DateTimeOffset now)
    {
        if (_ledger is not { } ledger || action.EventId != 11 || action.PreviousMotion is < 1 or > 5 || action.Motion is >= 1 and <= 5 ||
            participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        if (role >= LagRoleSlots || !ledger.HasGoal[role]) return;
        // C2S 11 places are world / 2, C2S 25 goals world / 8.
        var (x, z) = (action.X * 2, action.Z * 2);
        var (goalX, goalZ) = (ledger.GoalX[role] * PathUnitWorldScale, ledger.GoalZ[role] * PathUnitWorldScale);
        var r = (int)Math.Round(Math.Sqrt((double)(x - goalX) * (x - goalX) + (double)(z - goalZ) * (z - goalZ)));
        int cell;
        var master = MasterOfId(role);
        if (IsLieutenantSlot(role))
            cell = StopCellLieutenant + Math.Min((int)_ltCommand[master], 2);
        else
        {
            var near = false;
            for (var p = 0; p < ArenaBattleCodec.RoleCount && !near; p++)
                if (_seats[p] is { Populated: true, Connected: true } && !_gone[p])
                {
                    var (px, pz) = (_positions[p].X * 100, _positions[p].Z * 100);
                    near = (long)(goalX - px) * (goalX - px) + (long)(goalZ - pz) * (goalZ - pz) <=
                        (long)NearGoalAuthored * 100 * NearGoalAuthored * 100;
                }
            cell = _npcs.IsClientLeader(role) ? near ? StopCellLeaderNear : StopCellLeaderFar : near ? StopCellMemberNear : StopCellMemberFar;
        }
        var seat = ledger.Seats[participant];
        var bucket = 0;
        while (bucket < StopBucketLimits.Length && r >= StopBucketLimits[bucket]) bucket++;
        seat.Stops[cell * StopBuckets + bucket]++;
        seat.StopSamples[cell]++;
        seat.StopJump[cell] += Math.Max(0, CopyStopWorld - r);
        if (cell >= StopCellLieutenant)
        {
            var (mx, mz) = (_positions[master].X * 100, _positions[master].Z * 100);
            seat.StopMaster[cell] += (long)Math.Round(Math.Sqrt((double)(x - mx) * (x - mx) + (double)(z - mz) * (z - mz)));
        }
    }

    /// <summary>The client events line.</summary>
    private void EventsLine(string line)
    {
        if (_ledger is null) ConsoleLog.Info($"Arena match {Id}: {line}");
        else AuthorityLine(line);
    }

    private static int LagPercentile(int[] histogram, int start, int length, int samples, double share)
    {
        if (samples == 0) return -1;
        var goal = (int)Math.Ceiling(samples * share);
        var seen = 0;
        for (var index = 0; index < length; index++)
        {
            seen += histogram[start + index];
            if (seen >= goal) return index;
        }
        return length - 1;
    }

    private static string Scaled(int bucket, int scale) => bucket < 0 ? "-" : (bucket * scale).ToString();

    private static string Micro(int bucket) => bucket < 0 ? "-" : bucket == 0 ? "<1" : $"<{1L << bucket}";

    /// <summary>LinkTick, per seat per window: the ledger line (under on), else the flush pull line.</summary>
    private void LedgerLine(int p, DateTimeOffset now)
    {
        if (_ledger is not { } ledger)
        {
            FlushPullLine(p, now);
            return;
        }
        var seat = ledger.Seats[p];
        var text = new StringBuilder(640);
        text.Append($"p{p} lag ledger (log only) | gap p50/p90/p99 {Scaled(LagPercentile(seat.Gaps, 0, LagGapBuckets, seat.GapSamples, 0.5), LagGapBucketMs)}/")
            .Append($"{Scaled(LagPercentile(seat.Gaps, 0, LagGapBuckets, seat.GapSamples, 0.9), LagGapBucketMs)}/")
            .Append($"{Scaled(LagPercentile(seat.Gaps, 0, LagGapBuckets, seat.GapSamples, 0.99), LagGapBucketMs)} ms max {seat.GapMaxMs} (n {seat.GapSamples})")
            .Append($" | span>={CatchUpSpan} {seat.CatchUps} of {seat.SpanPackets} | relay gap lt/engaged/idle p50/p90/max ");
        for (var kind = 0; kind < RelayClasses; kind++)
        {
            var start = kind * RelayGapBuckets;
            text.Append(kind == 0 ? "" : ", ")
                .Append($"{Scaled(LagPercentile(seat.RelayGaps, start, RelayGapBuckets, seat.RelaySamples[kind], 0.5), RelayGapBucketMs)}/")
                .Append($"{Scaled(LagPercentile(seat.RelayGaps, start, RelayGapBuckets, seat.RelaySamples[kind], 0.9), RelayGapBucketMs)}/")
                .Append($"{(seat.RelaySamples[kind] == 0 ? "-" : seat.RelayMaxMs[kind].ToString())} (n {seat.RelaySamples[kind]})");
        }
        text.Append(" ms | 10/11/12/25 own/npc/lt/other");
        for (var slot = 0; slot < 4; slot++)
            text.Append($" {seat.Events[slot * 4]}/{seat.Events[slot * 4 + 1]}/{seat.Events[slot * 4 + 2]}/{seat.Events[slot * 4 + 3]}");
        text.Append($" | truncated {seat.Truncated} collapsed {seat.Collapsed} of {seat.Packets} | r_owner (world)");
        var cells = 0;
        for (var cell = 0; cell < StopCells; cell++)
        {
            var samples = seat.StopSamples[cell];
            if (samples == 0) continue;
            cells++;
            text.Append($" {StopCellNames[cell]} n {samples} [{seat.Stops[cell * StopBuckets]} {seat.Stops[cell * StopBuckets + 1]} " +
                $"{seat.Stops[cell * StopBuckets + 2]} {seat.Stops[cell * StopBuckets + 3]} {seat.Stops[cell * StopBuckets + 4]}] would jump " +
                $"{seat.StopJump[cell] / samples}");
            if (cell >= StopCellLieutenant) text.Append($" master {seat.StopMaster[cell] / samples}");
            text.Append(';');
        }
        if (cells == 0) text.Append(" none");
        text.Append($" | speed p50 npc/lt {SpeedPercentile(ledger, p, lieutenant: false)}/{SpeedPercentile(ledger, p, lieutenant: true)} world/s");
        var writes = seat.Wire.TakeWrites(seat.Write);
        text.Append($" | server us wait/hold/write p50/p99 {Micro(LagPercentile(seat.Wait, 0, seat.Wait.Length, seat.WaitSamples, 0.5))}/" +
            $"{Micro(LagPercentile(seat.Wait, 0, seat.Wait.Length, seat.WaitSamples, 0.99))} " +
            $"{Micro(LagPercentile(seat.Hold, 0, seat.Hold.Length, seat.HoldSamples, 0.5))}/{Micro(LagPercentile(seat.Hold, 0, seat.Hold.Length, seat.HoldSamples, 0.99))} " +
            $"{Micro(LagPercentile(seat.Write, 0, seat.Write.Length, writes, 0.5))}/{Micro(LagPercentile(seat.Write, 0, seat.Write.Length, writes, 0.99))} " +
            $"(n {seat.WaitSamples}/{seat.HoldSamples}/{writes}), depth max {seat.Wire.TakeDepthMax()}");
        var (pulls, answers) = TakeFlushPullCounts(p);
        text.Append($" | pulls {pulls} answers {answers}");
        AuthorityLine(text.ToString());
        seat.Clear();
    }

    /// <summary>The median walking speed (EMA per role) of the roles the seat owns, lieutenants or NPCs.</summary>
    private string SpeedPercentile(LagLedger ledger, int p, bool lieutenant)
    {
        var histogram = ledger.Scratch;
        Array.Clear(histogram);
        var samples = 0;
        for (var role = 0; role < LagRoleSlots; role++)
        {
            if (_npcOwner[role] != p || ledger.Speed[role] <= 0 || IsLieutenantSlot(role) != lieutenant) continue;
            histogram[Math.Min((int)Math.Round(ledger.Speed[role] / SpeedBucketWorld), SpeedBuckets - 1)]++;
            samples++;
        }
        return Scaled(LagPercentile(histogram, 0, SpeedBuckets, samples, 0.5), SpeedBucketWorld);
    }
}
