using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="Configuration.LuckTestingRule.Random"/> where a client's copies change without a press.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The end band before a copy's end: a client whose clock ran ahead.</summary>
    public static readonly TimeSpan LuckBandBefore = TimeSpan.FromMilliseconds(250);

    /// <summary>The end band after a copy's end: the latency of the packets that reach the client.</summary>
    public static readonly TimeSpan LuckBandAfter = TimeSpan.FromSeconds(1);

    /// <summary>The band after a copy's end for a client that dropped steps in its current link window.</summary>
    public static readonly TimeSpan LuckBandAfterDropped = TimeSpan.FromSeconds(10);

    private void LateLuck(int participant)
    {
        if (participant is < 0 or >= Views)
            return;
        var events = new ArenaBattleCodec.Events();
        var drawn = new List<string>(Views);
        foreach (var other in Participants)
        {
            if (other.Index is < 0 or >= Views || _selector[other.Index] == FlaskRingMirror.AdvanceSelectorUnset)
                continue;
            ArenaBattleCodec.AdvanceSelector(events, other.Index, _selector[other.Index]);
            _seenSelector[View(participant, other.Index)] = _selector[other.Index];
            drawn.Add($"p{other.Index}={_selector[other.Index]}");
        }
        if (events.Count == 0)
            return;
        var own = new Dictionary<long, List<byte[]>>(1);
        Queue(own, participant, events);
        FlushOrdered(own, ledger: false);
        _luckSent87++;
        if (_luckLines++ < LuckTraceLines)
            AuthorityLine($"luck: p{participant} populated: event 87 [{string.Join(", ", drawn)}]; no class-21 timer runs in its client");
    }

    /// <summary>
    /// The revival's withdrawal reached every populated seat (the revival loop, after its events 19 / 28): every client's copy of the
    /// participant's advance timer ends.
    /// </summary>
    private void LuckWithdrawn(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        if (participant is < 0 or >= Views)
            return;
        var now = _clock();
        var running = false;
        for (var viewer = 0; viewer < Views; viewer++)
        {
            running |= now < _seenAdvanceUntil[View(viewer, participant)];
            _seenAdvanceUntil[View(viewer, participant)] = default;
        }
        if (Find(participant) is not { } player || !IsClassTwentyOneHolder(player))
            return;
        FlushOrdered(outbound, ledger: false);
        if (running && _luckLines++ < LuckTraceLines)
            AuthorityLine($"luck: p{participant} withdrew: every client's copy of its advance timer cleared");
    }

    /// <summary>
    /// The viewer's class-21 test is uncertain now: no class-21 copy of its client runs past the band, and one ends within it (now − end ∈
    /// [−0.25 s, +1 s], +10 s after dropped steps).
    /// </summary>
    private bool LuckInBand(int viewer, DateTimeOffset now)
    {
        var after = _links[viewer] is { Dropped: > 0 } ? LuckBandAfterDropped : LuckBandAfter;
        var band = false;
        foreach (var other in Participants)
        {
            if (other.Index is < 0 or >= Views || !IsClassTwentyOneHolder(other))
                continue;
            var end = _seenAdvanceUntil[View(viewer, other.Index)];
            if (end == default)
                continue;
            var past = now - end;
            if (past < -LuckBandBefore)
                return false;
            if (past <= after)
                band = true;
        }
        return band;
    }

    /// <summary>What the viewer's client resolves for the owner's ring at its count with the class-21 test given.</summary>
    private byte LuckTypeIf(int viewer, int owner, ArenaParticipant player, bool own, bool running)
    {
        var at = View(viewer, owner);
        return FlaskRingMirror.TypeAtCount(new FlaskRingState(CampaignFlaskRing.LayoutOf(player.WeaponId),
            own ? _flasks[owner] : _seenFlasks[at], own ? _flaskColour[owner] : _seenColour[at],
            own ? _attackLevel[owner] : _seenCombo[at], TemperOf(owner), Rules.Mode, ArenaBattleCodec.ConfrontMeleeType, 0,
            ConfigurationFlags, player.Loadout?.SpecialItemId ?? 0, _seenSelector[at], running));
    }

    /// <summary>Whether the viewer's resolution of the owner's ring depends on a class-21 timer ending near now.</summary>
    private bool LuckAmbiguous(int viewer, int owner, ArenaParticipant player, DateTimeOffset now) =>
        LuckInBand(viewer, now) &&
        LuckTypeIf(viewer, owner, player, own: false, running: true) != LuckTypeIf(viewer, owner, player, own: false, running: false);

    /// <summary>The owner's own press in the end band of a class-21 timer of its client: refused, the ring kept.</summary>
    private bool LuckRefuses(int owner, ArenaParticipant player)
    {
        if (!LuckInBand(owner, _clock()))
            return false;
        var running = LuckTypeIf(owner, owner, player, own: true, running: true);
        var stopped = LuckTypeIf(owner, owner, player, own: true, running: false);
        if (running == stopped)
            return false;
        _luckRefusals++;
        if (_luckLines++ < LuckTraceLines)
            AuthorityLine($"luck: p{owner} upgrade refused: a class-21 advance of its client ends within the band (type {running} " +
                $"while it runs, {stopped} after; {_flasks[owner]} flasks, the ring kept)");
        return true;
    }

    /// <summary>The match's luck counts (FinishTold, after the wind slow's line).</summary>
    private void LogLuckSummary()
    {
        if (!LuckRandom || _luckDraws + _luckSent87 + _luckRefusals + _luckSkips == 0)
            return;
        ConsoleLog.Info($"Arena match {Id}: luck: draws {_luckDraws}, 87 sent {_luckSent87}, refusals {_luckRefusals}, " +
            $"skips {_luckSkips}.");
    }
}
