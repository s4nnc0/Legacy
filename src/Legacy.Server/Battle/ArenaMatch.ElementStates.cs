using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The rule of every match started afterwards (testing.elementStates, set once at start).</summary>
    public static void UseElementStatesRule(ElementStatesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.elementStates must be off or freeze.");
        ElementStatesRule = rule;
    }

    public static ElementStatesTestingRule ElementStatesRule { get; private set; } = ElementStatesTestingRule.Off;

    private readonly ElementStatesTestingRule _elementStates = ElementStatesRule;

    /// <summary>This match's rule is not <see cref="ElementStatesTestingRule.Off"/>.</summary>
    private bool ElementStatesOn => _elementStates != ElementStatesTestingRule.Off;

    /// <summary>The bits of the owner's state event 40 carries: freeze, bit 1 alone (burn and stun stay on the owner's screen).</summary>
    private byte ElementStatesMask => _elementStates == ElementStatesTestingRule.Freeze ? FrozenElementState : (byte)0;

    /// <summary>
    /// The server's own thaw of a freeze its owner's client did not end: the client's ice lasts 130 frames, 160 in snow, at 60 a second
    /// about 2.7 s at most.
    /// </summary>
    public static readonly TimeSpan ElementStateWatchdog = TimeSpan.FromSeconds(4);

    /// <summary>The element state lines a match writes at most (queued, written after the match lock).</summary>
    public const int ElementStateTraceLines = 100;

    /// <summary>The seat whose first report since its population was read (a seat bound again starts without).</summary>
    private readonly Seat?[] _elementStateReady = new Seat?[ArenaBattleCodec.RoleCount];

    /// <summary>[viewer × 8 + owner]: the state event 40 last set on the viewer's copy, and the viewer's seat it went to.</summary>
    private readonly byte[] _elementStateShown = new byte[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
    private readonly Seat?[] _elementStateShownSeat = new Seat?[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];

    /// <summary>When the owner's client last told a state event 40 carries (the watchdog counts from it).</summary>
    private readonly DateTimeOffset[] _elementStateSince = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    private bool _elementStateShownAny;
    private int _elementStateLines;
    private int _elementStateReports;
    private int _elementStateOthers;
    private int _elementStateSet;
    private int _elementStateCleared;
    private int _elementStateHeld;
    private int _elementStateWatchdog;
    private int _elementStateFell;
    private int _elementStateLeft;

    /// <summary>The start line of testing.elementStates.</summary>
    public static string ElementStatesStartLine(ElementStatesTestingRule rule) =>
        $"Element states: {rule} (" + (rule == ElementStatesTestingRule.Freeze
            ? "a player's own C2S 16 of role 0 goes as event 40 with its freeze bit alone (state & 2) to every other seat that " +
              "reported since its population and got the player's event 32, not while the player is down or gone; its thaw goes to " +
              $"the seats that got the freeze, and the server sends the thaw itself {ElementStateWatchdog.TotalSeconds:0} s after a " +
              "freeze its client did not end and after a fall or a leave; burn, stun and event 39 unchanged"
            : "C2S 16 is only counted; no event 40, so a player's freeze shows on its own screen alone") + ").";

    /// <summary>A report of a populated seat: its client has read its population answer (every event 32 in it).</summary>
    private void MarkElementReady(int participant, Seat seat)
    {
        if (participant is >= 0 and < ArenaBattleCodec.RoleCount)
            _elementStateReady[participant] = seat;
    }

    /// <summary>What event 40 last set on the viewer's copy of the owner; 0 for a seat bound since (its client was reset).</summary>
    private byte ElementShown(int slot, Seat seat) =>
        ReferenceEquals(_elementStateShownSeat[slot], seat) ? _elementStateShown[slot] : (byte)0;

    private void RelayElementStates(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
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
        if (!own || participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        _elementStateReports++;
        var told = OwnElementState(participant);
        var state = (byte)(told & ElementStatesMask);
        if (state != 0)
            _elementStateSince[participant] = now;
        var line = _elementStateLines < ElementStateTraceLines;
        var sent = line ? new List<string>() : null;
        var held = line ? new List<string>() : null;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            if (viewer == participant || _seats[viewer] is not { Populated: true, Connected: true } seat)
                continue;
            var slot = viewer * ArenaBattleCodec.RoleCount + participant;
            if (ElementShown(slot, seat) == state)
                continue;
            var role = ArenaBattleCodec.RoleOf(viewer, participant);
            if (state != 0)
            {
                var reason = _down[participant] ? $"p{participant} is down"
                    : _gone[participant] ? $"p{participant} is gone"
                    : !ReferenceEquals(_elementStateReady[viewer], seat) ? "no report since its population"
                    : !_spawnSeen[slot] ? $"no event 32 of p{participant}"
                    : null;
                if (reason is not null)
                {
                    _elementStateHeld++;
                    held?.Add($"p{viewer}: {reason}");
                    continue;
                }
                _elementStateSet++;
                _elementStateShownAny = true;
            }
            else
                _elementStateCleared++;
            ArenaBattleCodec.ElementState(RelayTo(relays, viewer), role, state);
            (_elementStateShown[slot], _elementStateShownSeat[slot]) = (state, seat);
            sent?.Add($"p{viewer} role {role}");
        }
        if (sent is not null && held is not null && (sent.Count > 0 || held.Count > 0))
        {
            _elementStateLines++;
            AuthorityLine($"p{participant} element state {told} (C2S 16 of role 0 from its own client): " +
                (sent.Count > 0 ? $"event 40 state {state} to [{string.Join(", ", sent)}]" : "no event 40") +
                (held.Count > 0 ? $"; held from [{string.Join(", ", held)}]" : "") + ".");
        }
    }

    private void ElementStatesTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!_elementStateShownAny)
            return;
        var still = false;
        for (var owner = 0; owner < ArenaBattleCodec.RoleCount; owner++)
        {
            var reason = _down[owner] ? 1 : _gone[owner] ? 2 : now - _elementStateSince[owner] >= ElementStateWatchdog ? 3 : 0;
            List<string>? cleared = null;
            for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
            {
                var slot = viewer * ArenaBattleCodec.RoleCount + owner;
                if (viewer == owner || _elementStateShown[slot] == 0)
                    continue;
                if (_seats[viewer] is not { } seat || !ReferenceEquals(_elementStateShownSeat[slot], seat))
                {
                    (_elementStateShown[slot], _elementStateShownSeat[slot]) = (0, null);
                    continue;
                }
                if (reason == 0)
                {
                    still = true;
                    continue;
                }
                var role = ArenaBattleCodec.RoleOf(viewer, owner);
                Queue(outbound, viewer, ArenaBattleCodec.ElementState(new ArenaBattleCodec.Events(), role, 0));
                (_elementStateShown[slot], _elementStateShownSeat[slot]) = (0, null);
                switch (reason)
                {
                    case 1: _elementStateFell++; break;
                    case 2: _elementStateLeft++; break;
                    default: _elementStateWatchdog++; break;
                }
                if (_elementStateLines < ElementStateTraceLines)
                    (cleared ??= []).Add($"p{viewer} role {role}");
            }
            if (cleared is null)
                continue;
            _elementStateLines++;
            AuthorityLine(reason switch
            {
                1 => $"p{owner} fell while frozen on other screens: the server's event 40 state 0 to [{string.Join(", ", cleared)}].",
                2 => $"p{owner} left while frozen on other screens: the server's event 40 state 0 to [{string.Join(", ", cleared)}].",
                _ => $"p{owner} frozen {(now - _elementStateSince[owner]).TotalMilliseconds:0} ms without its client's thaw: the server's " +
                     $"event 40 state 0 to [{string.Join(", ", cleared)}] (watchdog).",
            });
        }
        _elementStateShownAny = still;
    }

    /// <summary>One line at the end of a match that saw a player's C2S 16 (queued; written after the match lock).</summary>
    private void LogElementStatesSummary()
    {
        if (_elementStateReports + _elementStateOthers == 0)
            return;
        AuthorityLine($"element states ({_elementStates}): {_elementStateReports} C2S 16 report(s) of a player's own role 0, " +
            $"{_elementStateOthers} C2S 16 of other roles not relayed; event 40 from the owners' clients: {_elementStateSet} freeze(s), " +
            $"{_elementStateCleared} thaw(s), {_elementStateHeld} held; the server's thaws: {_elementStateWatchdog} after " +
            $"{ElementStateWatchdog.TotalSeconds:0} s, {_elementStateFell} after a fall, {_elementStateLeft} after a leave.");
    }
}
