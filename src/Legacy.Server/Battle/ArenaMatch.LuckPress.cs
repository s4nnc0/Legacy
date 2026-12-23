using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="Configuration.LuckTestingRule.Random"/> at a press.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The luck lines a match writes at most (queued, written after the match lock).</summary>
    public const int LuckTraceLines = 40;

    private int _luckDraws;
    private int _luckSent87;
    private int _luckRefusals;
    private int _luckSkips;
    private int _luckLines;

    /// <summary>The press draws: a class-21 holder, raw 0x23 at its count, Combo level 3.</summary>
    private bool LuckDraws(int owner, ArenaParticipant player) =>
        IsClassTwentyOneHolder(player) && _attackLevel[owner] >= 3 && _flasks[owner] is >= 0 and <= CampaignFlaskRing.MaximumFlasks &&
        CampaignFlaskRing.RawType(CampaignFlaskRing.LayoutOf(player.WeaponId), _flasks[owner]) == FlaskRingMirror.ClassTwentyOneAdvance;

    /// <summary>
    /// Client event 1 under the random rule, before the press is applied: false refuses it (the ring kept on both sides).
    /// </summary>
    private bool LuckPress(int owner, ArenaParticipant player, ref byte type, Dictionary<long, List<byte[]>> outbound)
    {
        if (owner is < 0 or >= Views || LuckRefuses(owner, player))
            return false;
        if (!LuckDraws(owner, player))
            return true;
        foreach (var participant in Participants)
            if (participant.Index is >= 0 and < Views)
                _selector[participant.Index] = DrawValue(LuckRoll(LuckValues));
        var seats = new List<int>(Views);
        foreach (var seat in PopulatedSeats(-1))
        {
            var viewer = seat.Participant;
            if (viewer is < 0 or >= Views)
                continue;
            var events = new ArenaBattleCodec.Events();
            foreach (var participant in Participants)
            {
                if (participant.Index is < 0 or >= Views)
                    continue;
                ArenaBattleCodec.AdvanceSelector(events, participant.Index, _selector[participant.Index]);
                _seenSelector[View(viewer, participant.Index)] = _selector[participant.Index];
            }
            Queue(outbound, viewer, events);
            _luckSent87++;
            seats.Add(viewer);
        }
        type = LuckTypeAtCount(owner, owner, player, own: true);
        _luckDraws++;
        if (_luckLines++ < LuckTraceLines)
            AuthorityLine($"luck: p{owner} class-21 advance -> type {type}; draw [" +
                string.Join(", ", Participants.Where(item => item.Index is >= 0 and < Views)
                    .Select(item => $"p{item.Index} v{_selector[item.Index]}->{15 + _selector[item.Index]}")) +
                $"] sent to {string.Join(",", seats.Select(seat => $"p{seat}"))}");
        return true;
    }

    private void SendLuckUpgrade(int owner, ArenaParticipant player, byte type, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        foreach (var seat in PopulatedSeats(-1))
        {
            var viewer = seat.Participant;
            if (viewer is < 0 or >= Views || owner is < 0 or >= Views)
                continue;
            var seen = LuckTypeAtCount(viewer, owner, player);
            if (seen != type || viewer != owner && LuckAmbiguous(viewer, owner, player, now))
            {
                _luckSkips++;
                if (_ringSkips++ < 30)
                    AuthorityLine($"flask upgrade of p{owner} type {type} not sent to p{viewer}: its client holds " +
                        $"{_seenFlasks[View(viewer, owner)]} flask(s), combo {_seenCombo[View(viewer, owner)]}, luck " +
                        $"{_seenSelector[View(viewer, owner)]} and resolves type {seen}" +
                        (seen == type ? " now, but a class-21 timer of its own ends within the band" : ""));
                continue;
            }
            Queue(outbound, viewer, [CampaignBattleCodec.BuildFlaskUpgrade(seat.Sequence, (byte)owner, type)]);
            var at = View(viewer, owner);
            _seenFlasks[at] = 0;
            if (type == 7)
                _seenCombo[at] = (byte)Math.Min(3, _seenCombo[at] + 1);
            if (type is 9 or >= 15 and <= 62)
                _seenAdvanceUntil[at] = ExtendTimer(_seenAdvanceUntil[at], now, AdvanceTimer + ItemTimerBonus(owner));
        }
        FlushOrdered(outbound, ledger: true);
    }

    /// <summary>
    /// The packets queued so far leave now, inside the lock, in their order; the same dictionary stays (empty) for the rest of the path.
    /// </summary>
    private void FlushOrdered(Dictionary<long, List<byte[]>> outbound, bool ledger)
    {
        if (outbound.Count == 0)
            return;
        if (!ledger || !LedgerFlush(outbound))
            Flush(outbound);
        outbound.Clear();
    }
}
