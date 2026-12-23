using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static BoundaryTestingRule _boundaryRule = BoundaryTestingRule.Solid;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseBoundaryRule(BoundaryTestingRule rule) =>
        _boundaryRule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.boundaries must be solid or capture.");

    public static BoundaryTestingRule BoundaryRule => _boundaryRule;

    private const int BoundaryLines = 40;

    private readonly BoundaryTestingRule _boundaries = _boundaryRule;
    private BoundaryGroups? _boundaryGroups;
    private int _boundaryTrace;

    private bool CapturesBoundaries => _boundaries == BoundaryTestingRule.Capture;

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string BoundaryStartLine(BoundaryTestingRule rule) => $"Boundaries: {rule} (" + (rule == BoundaryTestingRule.Capture
        ? $"scene kind {BattleBoundaries.MarkerKind} 'Boundary Marker', {BattleBoundaries.MarkerHealth} Life: a player of the team that " +
          "does not hold the stone's group (either team at a neutral one) lowers it by the structure damage, event 3 to the populated " +
          "seats; at 0 event 88 gives the whole group (its barriers kind 36 and stones) to that team and its stones are full again, " +
          "the other team takes it back the same way; no event 46, no drop, no timer; a later seat gets event 88 after its activation; " +
          $"0300.bin barriers in {BattleBoundaries.EntriesWithBarriers} map entries"
        : "hits on the Boundary Markers are ignored") + ").";

    /// <summary>The stones of the match's map and the owner of each group.</summary>
    private sealed class BoundaryGroups
    {
        public readonly bool[] IsMarker = new bool[BattleSceneObjects.MaximumObjects];
        public readonly byte[] GroupOf = new byte[BattleSceneObjects.MaximumObjects];
        public readonly byte[] LoadOwner = new byte[BattleSceneObjects.MaximumObjects];
        public readonly bool[] Taken = new bool[BattleSceneObjects.MaximumObjects];
        public readonly byte[] TakenBy = new byte[BattleSceneObjects.MaximumObjects];
        public readonly byte[] Named = new byte[BattleSceneObjects.MaximumObjects];
        public readonly bool[] HitLine = new bool[BattleSceneObjects.MaximumObjects];
        public readonly List<byte> Markers = [];
        public readonly List<BattleBoundary> All = [];

        /// <summary>The owner the clients hold for a stone: the group's taker once taken, else the stone's LoadData owner.</summary>
        public byte OwnerOf(byte marker) => Taken[GroupOf[marker]] ? TakenBy[GroupOf[marker]] : LoadOwner[marker];

        public string Members(byte group, int kind) =>
            string.Join("/", All.Where(item => item.Group == group && item.Kind == kind).Select(item => item.Index));
    }

    private BoundaryGroups BoundaryGroupsOf()
    {
        if (_boundaryGroups is { } built)
            return built;
        var groups = new BoundaryGroups();
        var kinds = new int[BattleSceneObjects.MaximumObjects];
        Array.Fill(kinds, -1);
        foreach (var item in Rules.SceneObjects)
            kinds[item.Index] = item.Kind;
        foreach (var item in BattleBoundaries.Of(Rules.Map, Rules.Variant))
        {
            if (kinds[item.Index] != item.Kind)
                continue;
            groups.All.Add(item);
            if (item.Kind != BattleBoundaries.MarkerKind)
                continue;
            groups.IsMarker[item.Index] = true;
            groups.GroupOf[item.Index] = item.Group;
            groups.LoadOwner[item.Index] = item.Owner;
            groups.Markers.Add(item.Index);
        }
        return _boundaryGroups = groups;
    }

    /// <summary>A player's hit on a 0300.bin object under capture: true when it was a stone (handled here).</summary>
    private bool BoundaryHit(int participant, ArenaParticipant player, BattleSceneObject target, Dictionary<long, List<byte[]>> outbound)
    {
        if (target.Kind != BattleBoundaries.MarkerKind)
            return false;
        var groups = BoundaryGroupsOf();
        var index = target.Index;
        if (!groups.IsMarker[index])
            return false;
        var team = (byte)(player.Team + 1);
        if (groups.OwnerOf(index) == team)
            return true;
        var damage = StructureHitDamage(participant);
        _sceneHealth[index] = BattleBoundaries.MarkerHealth;
        AimAtObject(participant, index, outbound);
        _sceneDamage[index] = (ushort)Math.Min(BattleBoundaries.MarkerHealth, _sceneDamage[index] + damage);
        var left = (ushort)(BattleBoundaries.MarkerHealth - _sceneDamage[index]);
        var group = groups.GroupOf[index];
        if (left > 0)
        {
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), index, left));
            if (!groups.HitLine[index] && _boundaryTrace < BoundaryLines)
            {
                groups.HitLine[index] = true;
                _boundaryTrace++;
                AuthorityLine($"p{participant} ({player.Name}) hit Boundary Marker {index} (group {group}): {left}/{BattleBoundaries.MarkerHealth}.");
            }
            return true;
        }
        var was = groups.OwnerOf(index);
        groups.Taken[group] = true;
        groups.TakenBy[group] = team;
        groups.Named[group] = index;
        foreach (var stone in groups.Markers)
            if (groups.GroupOf[stone] == group)
            {
                _sceneDamage[stone] = 0;
                groups.HitLine[stone] = false;
            }
        var seats = 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            var events = ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), index, 0);
            ArenaBattleCodec.Boundary(events, index, team);
            foreach (var stone in groups.Markers)
                if (groups.GroupOf[stone] == group)
                    ArenaBattleCodec.SceneHealth(events, stone, BattleBoundaries.MarkerHealth);
            Queue(outbound, seat.Participant, events);
            seats++;
        }
        if (_boundaryTrace++ < BoundaryLines)
            AuthorityLine($"p{participant} ({player.Name}) took Boundary Marker {index} (0/{BattleBoundaries.MarkerHealth}): group {group} " +
                $"(barrier {groups.Members(group, BattleBoundaries.BarrierKind)}, stone {groups.Members(group, BattleBoundaries.MarkerKind)}) " +
                $"owner {was} -> {team} (team {player.Team}); event 88 to {seats} seat(s), its stones full again.");
        return true;
    }

    /// <summary>For a seat that populates later: event 88 for every group taken so far (the scene load gave it LoadData's owner).</summary>
    private void LateBoundaries(ArenaBattleCodec.Events events)
    {
        if (_boundaryGroups is not { } groups)
            return;
        for (var group = 0; group < BattleSceneObjects.MaximumObjects; group++)
            if (groups.Taken[group])
                ArenaBattleCodec.Boundary(events, groups.Named[group], groups.TakenBy[group]);
    }
}
