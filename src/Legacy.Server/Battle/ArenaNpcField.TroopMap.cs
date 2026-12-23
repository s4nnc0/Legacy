using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopMapTestingRule _mapRule = TroopMapTestingRule.Off;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseMapRule(TroopMapTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopMap must be off or shared.");
        _mapRule = rule;
    }

    public static TroopMapTestingRule MapRule => _mapRule;

    /// <summary>The <c>troop map:</c> lines of one field.</summary>
    public const int MapLineLimit = 100;

    private readonly TroopMapTestingRule _map = _mapRule;

    /// <summary>The formations every seat's map shows down (event 20 decided) that are not back.</summary>
    private readonly HashSet<Group> _mapDown = [];

    private readonly List<(Group Group, int Role)> _mapDefeats = [];

    private readonly List<Group> _mapReturns = [];

    /// <summary>The formations whose event 15 went at their return and that have not come near a player since.</summary>
    private readonly HashSet<Group> _mapShown = [];

    /// <summary>The fallen roles of the returns since the last step taken (their event 33 goes before the event 15).</summary>
    private readonly List<ushort> _mapStale = [];

    private int _mapLines;

    /// <summary>The returns of each formation under shared.</summary>
    private readonly Dictionary<ushort, int> _mapReturnCount = [];

    /// <summary>Whether this field tells every seat what its map shows of a formation.</summary>
    public bool MapShared => _map == TroopMapTestingRule.Shared && !ViewsOn;

    public sealed record MapStep(IReadOnlyList<ushort> Defeated, IReadOnlyList<(ushort ObjectId, int TroopsBase)> Returned,
        IReadOnlyList<ushort> Stale)
    {
        public bool Empty => Defeated.Count == 0 && Returned.Count == 0 && Stale.Count == 0;
    }

    /// <summary>The start line of the rule.</summary>
    public static string MapStartLine(TroopMapTestingRule rule) =>
        $"Troop map: {rule} (" + (rule == TroopMapTestingRule.Shared
            ? "every populated seat gets event 20 when the last member of a soldier formation falls (in the flush of its event 7) " +
              "and when the survivors of a formation whose captain fell leave the field; at the formation's return event 33 for " +
              "its fallen roles no group took, a troops base's event 8, then event 15 to every seat, near a player or not; a seat " +
              "that populates later gets event 20 for every formation down and not back; troopReturn firstShown is not needed; " +
              $"a troop map: line for each step that tells the seats, at most {MapLineLimit} a match"
            : "no event 20; event 15 only when a returned formation comes again") + ").";

    /// <summary>The last member of a group fell, holding <paramref name="role"/> (its group is wiped).</summary>
    private void NoteMapDefeat(Group group, int role)
    {
        if (Returns(group) && group.Source.ObjectId < ObjectLimit && _mapDown.Add(group))
            _mapDefeats.Add((group, role));
    }

    /// <summary>A group leaves the field: when its captain fell, its dot goes on every seat.</summary>
    private void NoteMapWithdrawn(Group group)
    {
        if (group.LeaderDown && Returns(group) && group.Source.ObjectId < ObjectLimit && _mapDown.Add(group))
            _mapDefeats.Add((group, 0));
    }

    /// <summary>Whether a wiped formation's event 20 still waits (it rides the event 7 of its last member to every seat).</summary>
    public bool HasMapDefeats => _mapDefeats.Count > 0;

    /// <summary>The object of the formation wiped by the fall of <paramref name="role"/> whose event 20 still waits, or null.</summary>
    public ushort? MapRideOf(int role)
    {
        foreach (var (group, fallen) in _mapDefeats)
            if (fallen == role && role != 0 && _groups.Contains(group))
                return group.Source.ObjectId;
        return null;
    }

    /// <summary>A formation comes back.</summary>
    private void NoteMapReturn(Group group, List<ushort> retired)
    {
        for (var role = (int)CampaignNpcPlanner.FirstNpcRole; role < _fallenObject.Length; role++)
            if (_fallenObject[role] == group.Source.ObjectId + 1 && _roleGroup[role] is null && !retired.Contains((ushort)role))
            {
                retired.Add((ushort)role);
                _mapStale.Add((ushort)role);
                _fallenObject[role] = 0;
            }
        _mapDefeats.RemoveAll(item => item.Group == group);
        _mapDown.Remove(group);
        _mapShown.Remove(group);
        if (group.Source.ObjectId < ObjectLimit && !_mapReturns.Contains(group))
            _mapReturns.Add(group);
        _mapReturnCount[group.Source.ObjectId] = _mapReturnCount.GetValueOrDefault(group.Source.ObjectId) + 1;
    }

    /// <summary>A returned formation comes near a player: true when its event 15 went at its return (no second one).</summary>
    private bool MapReturnSent(Group group)
    {
        if (!MapShared)
            return false;
        if (_mapShown.Remove(group))
            return true;
        _mapReturns.Remove(group);
        return false;
    }

    /// <summary>The step's events for every seat.</summary>
    public MapStep TakeMapStep(IReadOnlyList<ushort> rearms, IReadOnlyList<ArenaNpcGroup> spawned)
    {
        var defeated = new List<ushort>();
        foreach (var (group, _) in _mapDefeats)
        {
            // A capture's rebuild may give the object to the new garrison: its fall is then the old group's only.
            if (_groups.Contains(group))
                defeated.Add(group.Source.ObjectId);
            else
                _mapDown.Remove(group);
        }
        _mapDefeats.Clear();
        var returned = new List<(ushort ObjectId, int TroopsBase)>();
        foreach (var group in _mapReturns)
        {
            returned.Add((group.Source.ObjectId, TroopsBaseOf(group.Source.ObjectId)));
            _mapShown.Add(group);
        }
        _mapReturns.Clear();
        foreach (var objectId in rearms)
            if (objectId < ObjectLimit && !spawned.Any(item => item.Object.ObjectId == objectId) && !returned.Any(item => item.ObjectId == objectId))
                returned.Add((objectId, TroopsBaseOf(objectId)));
        var step = new MapStep(defeated, returned, [.. _mapStale]);
        _mapStale.Clear();
        if ((defeated.Count > 0 || returned.Count > 0) && _mapLines < MapLineLimit && Log is { } log)
        {
            _mapLines++;
            log($"troop map: event 20 for [{string.Join(", ", defeated)}], event 15 for [{string.Join(", ", returned.Select(item => item.ObjectId))}] " +
                $"to every seat; {_mapDown.Count} formation(s) down on the map");
        }
        return step;
    }

    /// <summary>The objects of the formations that are down on every seat's map and not back (for a seat that populates now).</summary>
    public IReadOnlyList<ushort> MapDownObjects()
    {
        var objects = new List<ushort>();
        foreach (var group in _groups)
            if (_mapDown.Contains(group))
                objects.Add(group.Source.ObjectId);
        return objects;
    }

    internal IReadOnlyList<ushort> DownFormationsHook()
    {
        var objects = new List<ushort>();
        foreach (var group in _groups)
            if (Returns(group) && (group.Defeated || group.LeaderDown && !group.Active))
                objects.Add(group.Source.ObjectId);
        return objects;
    }
}
