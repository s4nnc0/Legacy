namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private const int FrameBits = 0x1FFFF;
    private static readonly HashSet<int> UrgentEvents = [7, 8, 10, 13, 14, 15, 26, 44];

    private sealed class SeatLink
    {
        public bool HasLast;
        public DateTimeOffset LastArrival;
        public uint LastSequence;
        public uint LastF;
        public uint LastT;
        public DateTimeOffset WindowStart;
        public int Packets, SequenceGaps, Steps, Dropped, GapMaxMs, Over400, PreFillMax, Npc9, LostMotion;
        public int StaleNpc, StalePvp, DropsEnvelope, DropsParse, DropsOrder;
        public readonly int[] StampsPerPacket = new int[16];
        public readonly int[] UrgentLag = new int[16];
        public int UrgentSamples;
        public readonly int[] Answers = new int[41];
        public int AnswerSamples;
        public int AnswerMinMs = int.MaxValue;

        public void Clear(DateTimeOffset now)
        {
            WindowStart = now;
            Packets = SequenceGaps = Steps = Dropped = GapMaxMs = Over400 = PreFillMax = Npc9 = LostMotion = 0;
            StaleNpc = StalePvp = DropsEnvelope = DropsParse = DropsOrder = 0;
            Array.Clear(StampsPerPacket);
            Array.Clear(UrgentLag);
            Array.Clear(Answers);
            UrgentSamples = AnswerSamples = 0;
            AnswerMinMs = int.MaxValue;
        }
    }

    private readonly SeatLink?[] _links = new SeatLink?[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _probeAt = new DateTimeOffset[NpcIds.Capacity * ArenaBattleCodec.RoleCount];
    private DateTimeOffset _nextLinkLog;

    private SeatLink LinkOf(int participant) => _links[participant] ??= new SeatLink { WindowStart = _clock() };

    /// <summary>One accepted class-65 packet of a seat (under the match lock), before its events are applied.</summary>
    private void ObservePacket(int participant, uint sequence, ReadOnlySpan<byte> payload,
        IReadOnlyList<ArenaBattleCodec.ClientEvent> events, DateTimeOffset arrival)
    {
        var link = LinkOf(participant);
        link.Packets++;
        if (link.HasLast)
        {
            var gap = sequence - link.LastSequence;
            if (gap is > 1 and < 1000) link.SequenceGaps += (int)(gap - 1);
            link.GapMaxMs = Math.Max(link.GapMaxMs, (int)Math.Min(int.MaxValue, (arrival - link.LastArrival).TotalMilliseconds));
            LedgerGap(participant, arrival - link.LastArrival);
        }
        link.LastSequence = sequence;
        link.LastArrival = arrival;

        var stamps = 0;
        var urgentSegment = 0;
        var trailingStart = payload.Length * 8;
        var trailing = true;
        for (var index = events.Count - 1; index >= 0 && trailing; index--)
        {
            if (events[index].Id == 25) trailingStart = events[index].BodyOffset - 6;
            else trailing = false;
        }
        foreach (var item in events)
        {
            switch (item.Id)
            {
                case 31:
                {
                    stamps++;
                    var frame = (uint)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 17);
                    var time = (uint)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 17, 17);
                    if (frame == FrameBits || time == FrameBits)
                    {
                        link.HasLast = false;
                        break;
                    }
                    if (link.HasLast && frame >= link.LastF && time >= link.LastT)
                    {
                        link.Steps += (int)(frame - link.LastF);
                        link.Dropped += (int)Math.Max(0, (long)(time - link.LastT) - (frame - link.LastF));
                    }
                    (link.LastF, link.LastT, link.HasLast) = (frame, time, true);
                    break;
                }
                case 9:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    if (ArenaNpcField.IsNpcRole(role) && _npcOwner[role] == participant) link.Npc9++;
                    break;
                }
            }
            if (urgentSegment == 0 && UrgentEvents.Contains(item.Id))
                urgentSegment = Math.Max(1, stamps);
        }
        link.StampsPerPacket[Math.Min(stamps, 15)]++;
        if (urgentSegment > 0 && stamps > 0)
        {
            link.UrgentLag[Math.Clamp(stamps - urgentSegment, 0, 15)]++;
            link.UrgentSamples++;
        }
        var preFill = trailingStart / 8;
        link.PreFillMax = Math.Max(link.PreFillMax, preFill);
        if (preFill > 400) link.Over400++;
        LedgerPacket(participant, payload, events, preFill);
    }

    /// <summary>A class-65 packet the battle connection could not take (0 envelope or size, 1 parse, 2 order).</summary>
    internal void NoteDroppedReport(int participant, int reason)
    {
        lock (_gate)
        {
            if (participant is < 0 or >= ArenaBattleCodec.RoleCount) return;
            HeardFrom(participant, _clock());
            var link = LinkOf(participant);
            switch (reason)
            {
                case 0: link.DropsEnvelope++; break;
                case 1: link.DropsParse++; break;
                default: link.DropsOrder++; break;
            }
        }
    }

    /// <summary>An S2C 30 for a role goes to a seat: its C2S 7 or 8 will time the seat's answer.</summary>
    private void NoteProbe(int participant, ushort role, DateTimeOffset now)
    {
        if (!ArenaNpcField.IsNpcRole(role) || participant is < 0 or >= ArenaBattleCodec.RoleCount) return;
        ref var at = ref _probeAt[role * ArenaBattleCodec.RoleCount + participant];
        if (at == default) at = now;
    }

    private void ObserveAnswer(int participant, ushort role, DateTimeOffset now)
    {
        if (!ArenaNpcField.IsNpcRole(role)) return;
        ref var at = ref _probeAt[role * ArenaBattleCodec.RoleCount + participant];
        if (at == default) return;
        var ms = (int)(now - at).TotalMilliseconds;
        at = default;
        if (ms < 0) return;
        if (ms > 3000)
        {
            _authorityCounters.AnswersLate++;
            return;
        }
        var link = LinkOf(participant);
        link.Answers[Math.Min(ms / 25, 40)]++;
        link.AnswerSamples++;
        link.AnswerMinMs = Math.Min(link.AnswerMinMs, ms);
        _authorityCounters.Answers++;
        _authorityCounters.AnswerSumMs += ms;
        _authorityCounters.AnswerMaxMs = Math.Max(_authorityCounters.AnswerMaxMs, ms);
    }

    private static int Percentile(int[] histogram, int samples, double share)
    {
        if (samples == 0) return -1;
        var goal = (int)Math.Ceiling(samples * share);
        var seen = 0;
        for (var index = 0; index < histogram.Length; index++)
        {
            seen += histogram[index];
            if (seen >= goal) return index;
        }
        return histogram.Length - 1;
    }

    /// <summary>A seat's hosting class in the window (log only).</summary>
    private static string LinkClass(SeatLink link)
    {
        if (link.GapMaxMs >= 1500 || link.Dropped > 0) return "stalled";
        if (link.Npc9 > 0 || link.Over400 > 0) return "overloaded";
        if (link.UrgentSamples >= 8 && Percentile(link.UrgentLag, link.UrgentSamples, 0.9) >= 5) return "coarse";
        return "healthy";
    }

    /// <summary>Each seat's link line every <see cref="NpcAuthorityOptions.SeatLogSeconds"/>.</summary>
    private void LinkTick(DateTimeOffset now)
    {
        if (now < _nextLinkLog) return;
        _nextLinkLog = now + TimeSpan.FromSeconds(_authority.SeatLogSeconds);
        foreach (var seat in PopulatedSeats(-1))
        {
            var p = seat.Participant;
            if (_links[p] is not { } link) continue;
            // A seat that has stopped sending shows its silence as its largest gap.
            if (link.LastArrival != default)
                link.GapMaxMs = Math.Max(link.GapMaxMs, (int)Math.Min(int.MaxValue, (now - link.LastArrival).TotalMilliseconds));
            var seconds = Math.Max(0.001, (now - link.WindowStart).TotalSeconds);
            var owned = 0;
            var active = 0;
            for (var role = 8; role < _npcOwner.Length; role++)
            {
                if (_npcOwner[role] != p) continue;
                owned++;
                if (now - _lastRelayedAt[role] <= TimeSpan.FromSeconds(1)) active++;
            }
            var stampsSamples = link.StampsPerPacket.Sum();
            AuthorityLine($"p{p} link {LinkClass(link)} (log only) | pk {link.Packets} ({link.Packets / seconds:0.0}/s, sequence gaps " +
                $"{link.SequenceGaps}) steps {link.Steps / seconds:0.0}/s dropped {link.Dropped} | steps/pk p50 " +
                $"{Percentile(link.StampsPerPacket, stampsSamples, 0.5)} p90 {Percentile(link.StampsPerPacket, stampsSamples, 0.9)} | gap max " +
                $"{link.GapMaxMs} ms | urgent lag p50/p90 {Percentile(link.UrgentLag, link.UrgentSamples, 0.5)}/" +
                $"{Percentile(link.UrgentLag, link.UrgentSamples, 0.9)} steps (n {link.UrgentSamples}) | answer p50/p90 " +
                $"{Math.Max(-1, Percentile(link.Answers, link.AnswerSamples, 0.5) * 25)}/{Math.Max(-1, Percentile(link.Answers, link.AnswerSamples, 0.9) * 25)} ms min " +
                $"{(link.AnswerSamples == 0 ? -1 : link.AnswerMinMs)} (n {link.AnswerSamples}) | prefill max {link.PreFillMax} B over400 " +
                $"{link.Over400} | npc C2S 9 {link.Npc9} lost motion {link.LostMotion} | C2S 30 npc/pvp {link.StaleNpc}/{link.StalePvp} | " +
                $"drops envelope/parse/order {link.DropsEnvelope}/{link.DropsParse}/{link.DropsOrder} | owns {owned} ({active} active)");
            LedgerLine(p, now);
            link.Clear(now);
        }
    }
}
