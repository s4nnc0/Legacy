using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static PlayerMapTestingRule _playerMapRule = PlayerMapTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UsePlayerMapRule(PlayerMapTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.playerMap has an unknown value ({(int)rule}).");
        _playerMapRule = rule;
    }

    public static PlayerMapTestingRule PlayerMapRule => _playerMapRule;

    /// <summary>The shortest time between two event 9 of a moving player to one seat, and of a player that stopped.</summary>
    public static readonly TimeSpan MapMoveInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan MapStopInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// One step of a C2S event 26 coordinate (world / 8) in half world units: the most it differs from an action's place.
    /// </summary>
    private const int MapPlaceStep = 4;

    public static string PlayerMapStartLine(PlayerMapTestingRule rule) => $"Player map: {rule} (" + (rule == PlayerMapTestingRule.Shared
        ? "a player's own reports, C2S 26 and its own C2S 10/11/12, add S2C 9 with its layout object and place to the relays of every " +
          "seat that holds its role, and so do the reports of a fill-in's owner and, to its master's team, of a lieutenant's; " +
          $"at most every {MapMoveInterval.TotalMilliseconds:0} ms while it moves and {MapStopInterval.TotalMilliseconds:0} ms " +
          "apart when it stops; a place held back goes with the first relay or tick after its time; a return's place goes with its " +
          "event 32 and a population answer has the last place of every other standing player; a fallen fill-in withdraws on its " +
          "owner's client with S2C 15 instead of S2C 19, which keeps it on that client's map; the client then shows an enemy " +
          "player's number near an ally, an ally's lieutenant or an own base as it decides"
        : "no S2C 9: every client keeps each other player's layout object at its start place, so the overview map tests an enemy " +
          "player's nearness to allies and bases against those places and seldom shows its number") + ").";

    /// <summary>The places of one match: each unit's last one, and what each seat was sent of it ([viewer × 16 + unit]).</summary>
    private sealed class PlayerMapPlaces
    {
        public readonly (ushort X, ushort Z)?[] Place = new (ushort X, ushort Z)?[MapUnits];
        public readonly bool[] Stopped = new bool[MapUnits];
        public readonly (ushort X, ushort Z)?[] Sent = new (ushort X, ushort Z)?[ArenaBattleCodec.RoleCount * MapUnits];
        public readonly DateTimeOffset[] SentAt = new DateTimeOffset[ArenaBattleCodec.RoleCount * MapUnits];
        public int Events;
        public int OfFillIns;
        public int OfLieutenants;
        public int AtPopulation;
        public int AtReturn;
        public int ByClock;
        public int Skipped;
        public int OwnerRearms;
    }

    private readonly PlayerMapPlaces? _playerMap = _playerMapRule == PlayerMapTestingRule.Shared ? new PlayerMapPlaces() : null;

    private bool PlayerMapShared => _playerMap is not null;

    /// <summary>C2S event 26: the player's place, and whether it stands (no movement angle).</summary>
    private void NoteMapMove(int participant, ReadOnlySpan<byte> payload, int bodyOffset) =>
        NoteMapPlace(participant, (int)ArenaBattleCodec.ReadBits(payload, bodyOffset, 14) * 4,
            (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 14, 14) * 4,
            ArenaBattleCodec.ReadBits(payload, bodyOffset + ArenaBattleCodec.MovementAngleOffset, 9) == ArenaBattleCodec.NoMovementAngle);

    /// <summary>An action of the player's own role: its place; a stop goes on while the action is at the stop's place.</summary>
    private void NoteMapAction(int participant, int x, int z)
    {
        if (_playerMap is { } map)
            NoteMapPlace(participant, x, z, map.Stopped[participant] && map.Place[participant] is { } place &&
                Math.Abs(place.X - x) <= MapPlaceStep && Math.Abs(place.Z - z) <= MapPlaceStep);
    }

    /// <summary>The place in half world units, held to what event 9 carries; a unit whose object it cannot name has none.</summary>
    private void NoteMapPlace(int unit, int x, int z, bool stopped)
    {
        if (_playerMap is not { } map || MapObjectOf(unit) is not { } objectId)
            return;
        if (objectId > ArenaBattleCodec.LastPlacedObject)
        {
            map.Skipped++;
            return;
        }
        map.Place[unit] = ((ushort)Math.Clamp(x, 0, (int)ArenaBattleCodec.LastPlacedCoordinate),
            (ushort)Math.Clamp(z, 0, (int)ArenaBattleCodec.LastPlacedCoordinate));
        map.Stopped[unit] = stopped;
    }

    /// <summary>The seat was not sent the unit's last place, may get it, and the time since its last event 9 is up.</summary>
    private bool MapPlaceDue(PlayerMapPlaces map, int viewer, int unit, DateTimeOffset now)
    {
        if (viewer == unit || map.Place[unit] is not { } place)
            return false;
        var pair = viewer * MapUnits + unit;
        if (map.Sent[pair] is { } sent && (sent == place ||
                now - map.SentAt[pair] < (map.Stopped[unit] ? MapStopInterval : MapMoveInterval)))
            return false;
        if (IsFillInUnit(unit) && !FillInPlaceMayGo(viewer)) return false;
        return HoldsMapUnit(viewer, unit);
    }

    private void AppendMapPlace(PlayerMapPlaces map, ArenaBattleCodec.Events events, int viewer, int unit, DateTimeOffset now)
    {
        if (map.Place[unit] is not { } place || MapObjectOf(unit) is not { } objectId)
            return;
        ArenaBattleCodec.ObjectPlace(events, objectId, place.X, place.Z);
        var pair = viewer * MapUnits + unit;
        map.Sent[pair] = place;
        map.SentAt[pair] = now;
        CountMapPlace(map, unit);
    }

    /// <summary>The end of a report: every place that is due goes at the end of the relays that leave for its seat.</summary>
    private void ShareMapPlaces(int reporter, Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        if (_playerMap is not { } map)
            return;
        foreach (var seat in SeatsExcept(reporter))
        {
            if (!relays.TryGetValue(seat.Participant, out var relay) || relay.Count == 0)
                continue;
            for (var unit = 0; unit < MapUnits; unit++)
                if (MapPlaceDue(map, seat.Participant, unit, now))
                    AppendMapPlace(map, relay, seat.Participant, unit, now);
        }
    }

    /// <summary>The clock: a place that is due and no relay took since goes on its own, one packet a seat.</summary>
    private void MapPlacesTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_playerMap is not { } map)
            return;
        foreach (var seat in SeatsExcept(-1))
        {
            ArenaBattleCodec.Events? events = null;
            for (var unit = 0; unit < MapUnits; unit++)
                if (MapPlaceDue(map, seat.Participant, unit, now))
                {
                    AppendMapPlace(map, events ??= new ArenaBattleCodec.Events(), seat.Participant, unit, now);
                    map.ByClock++;
                }
            if (events is not null)
                Queue(outbound, seat.Participant, events);
        }
    }

    /// <summary>
    /// The return of a fallen player or fill-in: its last place is the return's from now on, also when no other seat is there.
    /// </summary>
    private void NoteMapReturn(int participant, CampaignMeleeObject place) =>
        NoteMapPlace(participant, place.X * 50, place.Z * 50, stopped: false);

    /// <summary>The return to another client, after its event 32 at the same place.</summary>
    private void ShareMapReturn(ArenaBattleCodec.Events events, int viewer, int participant, DateTimeOffset now)
    {
        if (_playerMap is not { } map || map.Place[participant] is null)
            return;
        AppendMapPlace(map, events, viewer, participant, now);
        map.AtReturn++;
    }

    /// <summary>A population answer.</summary>
    private void PopulateMapPlaces(ArenaBattleCodec.Events spawns, int viewer, DateTimeOffset now)
    {
        if (_playerMap is not { } map)
            return;
        for (var unit = 0; unit < MapUnits; unit++)
        {
            map.Sent[viewer * MapUnits + unit] = null;
            if (unit == viewer || map.Place[unit] is null || !InMapPopulation(viewer, unit))
                continue;
            AppendMapPlace(map, spawns, viewer, unit, now);
            map.AtPopulation++;
        }
    }

    /// <summary>One line with the result of a battle under shared.</summary>
    private void NoteMapSummary()
    {
        if (_playerMap is { } map)
            AuthorityLine($"player map: {map.Events} S2C 9 ({map.AtPopulation} at population, {map.AtReturn} at a return, {map.ByClock} by the " +
                $"clock; {map.OfFillIns} of fill-ins, {map.OfLieutenants} of lieutenants), {map.Skipped} place(s) skipped " +
                $"(object above 0x{ArenaBattleCodec.LastPlacedObject:X}), {map.OwnerRearms} S2C 15 to a fill-in's owner.");
    }
}
