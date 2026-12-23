namespace Legacy.Server.Battle;

/// <summary><see cref="Configuration.RoleEventsTestingRule.Spawned"/>, the role events besides event 38.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The seat that populated while its player was down, and the revive that was then due.</summary>
    private readonly Seat?[] _boundWhileDown = new Seat?[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _boundWhileDownRevive = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    private int _ownBindsWhileDown;
    private int _relaysNotHeld;
    private int _livesNotBound;
    private int _pickupsNotBound;
    private int _roleGateLines;
    private const int RoleGateLineLimit = 12;

    /// <summary>The population of a seat whose player is down.</summary>
    private bool BindsOwnWhileDown(ArenaBattleCodec.Events spawns, int participant, ArenaParticipant other)
    {
        if (other.Index != participant || !_down[participant] || _seats[participant] is not { } seat)
            return false;
        ArenaBattleCodec.Spawn(spawns, participant, other.Spawn, _maximum[participant], 0);
        SawSpawn(participant, participant);
        _boundWhileDown[participant] = seat;
        _boundWhileDownRevive[participant] = _reviveAt[participant];
        _ownBindsWhileDown++;
        AuthorityLine($"p{participant} populates while down: its own event 32 (role 0, Life {_maximum[participant]}) goes before " +
            "event 31 of role 0; its relays wait for its return (the other clients do not show it standing).");
        return true;
    }

    /// <summary>The player is down since its seat's population (its own client shows it standing).</summary>
    private bool StandsWhileDown(int participant) =>
        _down[participant] && _boundWhileDown[participant] is { } seat && ReferenceEquals(seat, _seats[participant]) &&
        _boundWhileDownRevive[participant] == _reviveAt[participant];

    /// <summary>A relay of the owner's own role reaches the viewer's client.</summary>
    private bool RelaysOwnRole(int viewer, int owner, int relayed)
    {
        if (HoldsRole(viewer, owner) && !StandsWhileDown(owner))
            return true;
        _relaysNotHeld++;
        if (_roleGateLines++ < RoleGateLineLimit)
            AuthorityLine($"relay {relayed} of p{owner} (role {ArenaBattleCodec.RoleOf(viewer, owner)} there) not sent to p{viewer}: " +
                (StandsWhileDown(owner) ? $"p{owner} is down since its population" : $"its client does not hold p{owner}'s role yet") + ".");
        return false;
    }

    /// <summary>The viewer's client got the owner's event 32 (a place without a participant keeps its own guards).</summary>
    private bool RoleBound(int viewer, int owner) =>
        viewer is >= 0 and < ArenaBattleCodec.RoleCount && owner is >= 0 and < ArenaBattleCodec.RoleCount &&
        (Find(owner) is null || _spawnSeen[viewer * ArenaBattleCodec.RoleCount + owner]);

    /// <summary>C2S 10/11/12 of the reporter's own role as S2C 34/35/51 to the seats that hold it.</summary>
    private void RelayOwnAction(int participant, ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item,
        Dictionary<int, ArenaBattleCodec.Events> relays)
    {
        var relayed = item.Id switch { 10 => 34, 11 => 35, _ => 51 };
        foreach (var other in SeatsExcept(participant))
            if (RelaysOwnRole(other.Participant, participant, relayed))
                ArenaBattleCodec.Relay(RelayTo(relays, other.Participant), item.Id,
                    ArenaBattleCodec.RoleOf(other.Participant, participant), payload, item.BodyOffset);
    }

    /// <summary>C2S 25 of the reporter's own role as S2C 55 to the seats that hold it.</summary>
    private void RelayOwnPath(int participant, ReadOnlySpan<byte> payload, int bodyOffset, (uint X, uint Z)? lead,
        Dictionary<int, ArenaBattleCodec.Events> relays)
    {
        foreach (var other in SeatsExcept(participant))
            if (RelaysOwnRole(other.Participant, participant, 55))
                RelayPathFor(RelayTo(relays, other.Participant), ArenaBattleCodec.RoleOf(other.Participant, participant), payload,
                    bodyOffset, lead);
    }

    /// <summary>C2S 26 of the reporter as S2C 10 to the seats that hold its role.</summary>
    private void RelayOwnMovement(int participant, ReadOnlySpan<byte> payload, int bodyOffset, Dictionary<int, ArenaBattleCodec.Events> relays)
    {
        foreach (var other in SeatsExcept(participant))
            if (RelaysOwnRole(other.Participant, participant, 10))
                ArenaBattleCodec.RelayMovement(RelayTo(relays, other.Participant), ArenaBattleCodec.RoleOf(other.Participant, participant),
                    payload, bodyOffset);
    }

    /// <summary>C2S 15 or 46 of the reporter's own role as S2C 36 to the seats that hold it.</summary>
    private void RelayOwnFacing(int participant, ReadOnlySpan<byte> payload, int bodyOffset, Dictionary<int, ArenaBattleCodec.Events> relays)
    {
        foreach (var other in SeatsExcept(participant))
            if (RelaysOwnRole(other.Participant, participant, 36))
                ArenaBattleCodec.RelayFacing(RelayTo(relays, other.Participant), ArenaBattleCodec.RoleOf(other.Participant, participant),
                    payload, bodyOffset);
    }

    /// <summary>
    /// A push that starts with event 37 of a player's role goes only to a client that got the player's event 32 (true: it goes).
    /// </summary>
    private bool LifeBoundFor(int viewer, ArenaBattleCodec.Events events)
    {
        var role = events.LeadingRole(37);
        if (role is < 0 or >= ArenaBattleCodec.RoleCount)
            return true;
        var owner = ArenaBattleCodec.ParticipantOf(viewer, (byte)role);
        if (RoleBound(viewer, owner))
            return true;
        _livesNotBound++;
        if (_roleGateLines++ < RoleGateLineLimit)
            AuthorityLine($"event 37 of p{owner}'s Life (role {role} there) not sent to p{viewer}: its client has no event 32 of " +
                $"p{owner}; the event 32 that binds the role carries the Life.");
        return false;
    }

    /// <summary>Event 42 of a pickup to every seat whose client got the picker's event 32.</summary>
    private void BroadcastPickup(byte slot, int participant, Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var seat in PopulatedSeats(-1))
        {
            if (RoleBound(seat.Participant, participant))
            {
                Queue(outbound, seat.Participant, [CampaignBattleCodec.BuildItemPickup(seat.Sequence, slot,
                    ArenaBattleCodec.RoleOf(seat.Participant, participant))]);
                continue;
            }
            _pickupsNotBound++;
            if (_roleGateLines++ < RoleGateLineLimit)
                AuthorityLine($"event 42 of p{participant}'s pickup (slot {slot}) not sent to p{seat.Participant}: its client has no " +
                    $"event 32 of p{participant}.");
        }
    }

    /// <summary>The flask of a pickup in the copies of the seats whose client got event 42 for it.</summary>
    private void SeeBoundPickup(int participant, int colour)
    {
        foreach (var seat in PopulatedSeats(-1))
            if (RoleBound(seat.Participant, participant))
                SeePickup(seat.Participant, participant, colour);
    }

    private string RoleGateSummary() =>
        $"{_relaysNotHeld} relay(s), {_livesNotBound} event 37 and {_pickupsNotBound} event 42 not sent to a client without the " +
        $"player's role; {_ownBindsWhileDown} own event 32 for a seat populated while down";

    private bool RoleGateActed => _relaysNotHeld + _livesNotBound + _pickupsNotBound + _ownBindsWhileDown > 0;
}
