namespace Legacy.Server.Battle;

/// <summary>The burn under element states (<see cref="BurnShown"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The burn bit a player's state carries now.</summary>
    private byte PlayerBurnBit(int participant) =>
        participant is >= 0 and < ArenaBattleCodec.RoleCount && _burning[participant] && !_down[participant] && !_gone[participant]
            ? BurningElementState : (byte)0;

    /// <summary>After the report's hits.</summary>
    private void RelayBurnStates(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        var own = false;
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            if (item.Id != ElementStateEvent || item.BodyLength != ElementStateBits)
                continue;
            if (ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7) == 0)
                own = true;
            else
                _elementStateOthers++;
        }
        if (participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var changed = _burnChanged[participant];
        _burnChanged[participant] = false;
        if (!own && !changed)
            return;
        if (own)
            _elementStateReports++;
        var told = OwnElementState(participant);
        var freeze = (byte)(told & ElementStatesMask);
        if (own && freeze != 0)
            _elementStateSince[participant] = now;
        var state = (byte)(freeze | PlayerBurnBit(participant));
        var line = _burnLines < BurnTraceLines;
        var sent = line ? new List<string>() : null;
        var held = line ? new List<string>() : null;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            if (viewer == participant || _seats[viewer] is not { Populated: true, Connected: true } seat)
                continue;
            var slot = viewer * ArenaBattleCodec.RoleCount + participant;
            var shown = ElementShown(slot, seat);
            if (shown == state)
                continue;
            var role = ArenaBattleCodec.RoleOf(viewer, participant);
            if ((state & ~shown) != 0)
            {
                var reason = _down[participant] ? $"p{participant} is down"
                    : _gone[participant] ? $"p{participant} is gone"
                    : !ReferenceEquals(_elementStateReady[viewer], seat) ? "no report since its population"
                    : !_spawnSeen[slot] ? $"no event 32 of p{participant}"
                    : null;
                if (reason is not null)
                {
                    if ((state & ~shown & FrozenElementState) != 0) _elementStateHeld++;
                    if ((state & ~shown & BurningElementState) != 0) _fireHeld++;
                    held?.Add($"p{viewer}: {reason}");
                    continue;
                }
            }
            CountStateBits(shown, state);
            if (state != 0)
                _elementStateShownAny = true;
            ArenaBattleCodec.ElementState(RelayTo(relays, viewer), role, state);
            (_elementStateShown[slot], _elementStateShownSeat[slot]) = (state, seat);
            sent?.Add($"p{viewer} role {role}");
        }
        if (sent is not null && held is not null && (sent.Count > 0 || held.Count > 0) && BurnLine())
            AuthorityLine($"p{participant} {(PlayerBurnBit(participant) != 0 ? "burning" : "not burning")}, C2S 16 state {told}: " +
                (sent.Count > 0 ? $"event 40 state {state} to [{string.Join(", ", sent)}]" : "no event 40") +
                (held.Count > 0 ? $"; held from [{string.Join(", ", held)}]" : "") + ".");
    }

    /// <summary>The freeze and burn bits event 40 sets and clears on a copy (the freeze counted as the freeze relay counts it).</summary>
    private void CountStateBits(byte shown, byte state)
    {
        if ((state & ~shown & FrozenElementState) != 0) _elementStateSet++;
        if ((shown & ~state & FrozenElementState) != 0) _elementStateCleared++;
        if ((state & ~shown & BurningElementState) != 0) _fireSet++;
        if ((shown & ~state & BurningElementState) != 0) _fireCleared++;
    }

    /// <summary>The clock, in place of the freeze relay's.</summary>
    private void BurnStatesTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!_elementStateShownAny)
            return;
        var still = false;
        for (var owner = 0; owner < ArenaBattleCodec.RoleCount; owner++)
        {
            var reason = _down[owner] ? "fell" : _gone[owner] ? "left" : null;
            var burn = PlayerBurnBit(owner);
            var thawDue = now - _elementStateSince[owner] >= ElementStateWatchdog;
            List<string>? cleared = null;
            for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
            {
                var slot = viewer * ArenaBattleCodec.RoleCount + owner;
                var shown = _elementStateShown[slot];
                if (viewer == owner || shown == 0)
                    continue;
                if (_seats[viewer] is not { } seat || !ReferenceEquals(_elementStateShownSeat[slot], seat))
                {
                    (_elementStateShown[slot], _elementStateShownSeat[slot]) = (0, null);
                    continue;
                }
                var keep = (byte)((shown & burn) | (thawDue ? 0 : shown & FrozenElementState));
                if (reason is not null)
                    keep = 0;
                if (keep == shown)
                {
                    still = true;
                    continue;
                }
                if ((shown & ~keep & FrozenElementState) != 0)
                {
                    if (reason == "fell") _elementStateFell++;
                    else if (reason == "left") _elementStateLeft++;
                    else _elementStateWatchdog++;
                }
                if ((shown & ~keep & BurningElementState) != 0)
                    _fireCleared++;
                var role = ArenaBattleCodec.RoleOf(viewer, owner);
                Queue(outbound, viewer, ArenaBattleCodec.ElementState(new ArenaBattleCodec.Events(), role, keep));
                if (keep == 0)
                    (_elementStateShown[slot], _elementStateShownSeat[slot]) = (0, null);
                else
                {
                    (_elementStateShown[slot], _elementStateShownSeat[slot]) = (keep, seat);
                    still = true;
                }
                if (_burnLines < BurnTraceLines)
                    (cleared ??= []).Add($"p{viewer} role {role} state {keep}");
            }
            if (cleared is not null && BurnLine())
                AuthorityLine($"p{owner} " + (reason ?? ((thawDue ? "frozen without its client's thaw" : "") +
                    (burn == 0 ? (thawDue ? ", " : "") + "no longer burning" : ""))) +
                    $": the server's event 40 to [{string.Join(", ", cleared)}].");
        }
        _elementStateShownAny = still;
    }
}
