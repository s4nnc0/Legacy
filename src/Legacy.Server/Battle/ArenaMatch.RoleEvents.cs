using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary><see cref="RoleEventsTestingRule.Spawned"/>: S2C event 38 only for a role the receiving client holds.</summary>
public sealed partial class ArenaMatch
{
    private static RoleEventsTestingRule _roleEventsRule = RoleEventsTestingRule.Legacy;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseRoleEventsRule(RoleEventsTestingRule rule) =>
        _roleEventsRule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "roleEvents");

    public static RoleEventsTestingRule RoleEventsRule => _roleEventsRule;

    public static string RoleEventsStartLine(RoleEventsTestingRule rule) => $"Role events: {rule} (" + (rule == RoleEventsTestingRule.Spawned
        ? "event 38 for a role goes to a seat only after its first report since its population and only for a role whose event 32 " +
          "it got; the rest waits: its population answer carries its owed gauges after their event 32, the clock the others once it " +
          "holds the role, each with the gauge's value then; a player's relays (10, 34/35/51, 36, 55) go only to a seat that holds " +
          "its role, its event 37 and 42 only to a seat that got its event 32, and a seat populating while its player is down gets " +
          "its own event 32 before event 31"
        : "event 38 goes to any connected seat, also one whose population answer is not out yet (the client then reads a null " +
          "actor)") + ").";

    private readonly RoleEventsTestingRule _roleEvents = _roleEventsRule;

    private bool SpawnedRoleEvents => _roleEvents == RoleEventsTestingRule.Spawned;

    /// <summary>The seat whose first report since its population was read (a seat bound again starts without).</summary>
    private readonly Seat?[] _rolesReady = new Seat?[ArenaBattleCodec.RoleCount];

    /// <summary>[viewer × 8 + owner]: the viewer's client is owed the owner's gauge.</summary>
    private readonly bool[] _gaugeOwed = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
    private int _owedGauges;
    private int _gaugesHeld;
    private int _gaugesDelivered;

    /// <summary>A report of a populated seat: from now on it holds every role whose event 32 it got.</summary>
    private void MarkRolesReady(int participant, Seat seat)
    {
        if (SpawnedRoleEvents && participant is >= 0 and < ArenaBattleCodec.RoleCount)
            _rolesReady[participant] = seat;
    }

    /// <summary>
    /// The viewer's connected client holds the owner's role: it reported since its population, and for another participant's role it got
    /// that role's event 32.
    /// </summary>
    private bool HoldsRole(int viewer, int owner) =>
        viewer is >= 0 and < ArenaBattleCodec.RoleCount && owner is >= 0 and < ArenaBattleCodec.RoleCount &&
        _seats[viewer] is { Populated: true, Connected: true } seat && ReferenceEquals(_rolesReady[viewer], seat) &&
        (owner == viewer || _spawnSeen[viewer * ArenaBattleCodec.RoleCount + owner]);

    /// <summary>Event 38 of the owner's gauge to the viewer (role 0 for its own), or the viewer owes it.</summary>
    private void QueueGauge(Dictionary<long, List<byte[]>> outbound, int viewer, int owner, ushort value)
    {
        if (HoldsRole(viewer, owner))
            Queue(outbound, viewer, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), ArenaBattleCodec.RoleOf(viewer, owner), value));
        else
            Owe(viewer, owner, value);
    }

    /// <summary>Event 38 of the owner's gauge appended to the viewer's events (true), or the viewer owes it.</summary>
    private bool AppendGauge(ArenaBattleCodec.Events events, int viewer, int owner, ushort value)
    {
        if (HoldsRole(viewer, owner))
        {
            ArenaBattleCodec.Musou(events, ArenaBattleCodec.RoleOf(viewer, owner), value);
            return true;
        }
        Owe(viewer, owner, value);
        return false;
    }

    /// <summary>A connected viewer owes the gauge (a seat that is not connected gets nothing, as Queue drops it).</summary>
    private void Owe(int viewer, int owner, ushort value)
    {
        if (viewer is < 0 or >= ArenaBattleCodec.RoleCount || owner is < 0 or >= ArenaBattleCodec.RoleCount ||
            _seats[viewer] is not { Connected: true } seat)
            return;
        _gaugesHeld++;
        var slot = viewer * ArenaBattleCodec.RoleCount + owner;
        if (_gaugeOwed[slot])
            return;
        _gaugeOwed[slot] = true;
        _owedGauges++;
        AuthorityLine($"event 38 of p{owner}'s gauge ({value}, role {ArenaBattleCodec.RoleOf(viewer, owner)} there) held for " +
            $"p{viewer}: " + (!seat.Populated ? "its population answer is not built yet"
                : !ReferenceEquals(_rolesReady[viewer], seat) ? "no report since its population"
                : $"its client has no event 32 of p{owner}") + ".");
    }

    /// <summary>The population answer's owed gauges: those whose event 32 it carries (role 0 after the seat's own spawn).</summary>
    private List<byte[]> OwedGauges(int participant, int sequence)
    {
        if (_owedGauges == 0 || participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return [];
        var events = new ArenaBattleCodec.Events();
        for (var owner = 0; owner < ArenaBattleCodec.RoleCount; owner++)
        {
            var slot = participant * ArenaBattleCodec.RoleCount + owner;
            if (!_gaugeOwed[slot] || !_spawnSeen[slot])
                continue;
            _gaugeOwed[slot] = false;
            _owedGauges--;
            if (_seats[owner]?.Musou is not { } gauge)
                continue;
            ArenaBattleCodec.Musou(events, ArenaBattleCodec.RoleOf(participant, owner), gauge.Value);
            _gaugesDelivered++;
        }
        if (events.Count == 0)
            return [];
        AuthorityLine($"p{participant}'s population answer carries {events.Count} owed event 38, after its event 32.");
        return [events.Build(sequence)];
    }

    /// <summary>The clock: every owed gauge whose role its connected seat now holds, with the gauge's value now.</summary>
    private void DeliverOwedGauges(Dictionary<long, List<byte[]>> outbound)
    {
        if (_owedGauges == 0)
            return;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            ArenaBattleCodec.Events? events = null;
            for (var owner = 0; owner < ArenaBattleCodec.RoleCount; owner++)
            {
                var slot = viewer * ArenaBattleCodec.RoleCount + owner;
                if (!_gaugeOwed[slot] || !HoldsRole(viewer, owner) || _down[owner] || _gone[owner] && !_stand[owner] ||
                    _seats[owner]?.Musou is { Active: true })
                    continue;
                _gaugeOwed[slot] = false;
                _owedGauges--;
                if (_seats[owner]?.Musou is not { } gauge)
                    continue;
                ArenaBattleCodec.Musou(events ??= new ArenaBattleCodec.Events(), ArenaBattleCodec.RoleOf(viewer, owner), gauge.Value);
                _gaugesDelivered++;
            }
            if (events is not null)
                Queue(outbound, viewer, events);
        }
    }

    private void LogRoleEventsSummary()
    {
        if (SpawnedRoleEvents && (_gaugesHeld > 0 || RoleGateActed))
            ConsoleLog.Info($"Arena match {Id}: role events: {_gaugesHeld} event 38 held for seats that did not hold the role yet; " +
                $"{_gaugesDelivered} owed gauge(s) delivered, {_owedGauges} still owed; {RoleGateSummary()}.");
    }
}
