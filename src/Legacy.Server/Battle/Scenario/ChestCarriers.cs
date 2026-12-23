namespace Legacy.Server.Battle.Scenario;

internal sealed class ChestCarriers
{
    internal const int PerSide = 2;

    /// <summary>
    /// Quest 546's carriers (CAPF 713, its team 1 section: the four training officers, objects 267..270, prototypes 30..33).
    /// </summary>
    internal static ReadOnlySpan<ushort> Quest546 => [267, 268];

    private readonly ushort[] _objects;
    private readonly byte[] _teams;
    private readonly bool[] _felled;
    private readonly int[] _fallenOf = new int[2];

    private ChestCarriers(ushort[] objects, byte[] teams)
    {
        _objects = objects;
        _teams = teams;
        _felled = new bool[objects.Length];
    }

    /// <summary>No carrier (574, 545: their officers are all of team 2).</summary>
    internal static ChestCarriers None { get; } = new([], []);

    internal int Count => _objects.Length;

    internal ushort ObjectAt(int index) => _objects[index];

    internal byte TeamAt(int index) => _teams[index];

    internal static ChestCarriers Choose(IReadOnlyList<(ushort Object, byte Team)> candidates, Func<int, int> roll)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(roll);
        var objects = new List<ushort>();
        var teams = new List<byte>();
        for (byte team = 0; team <= 1; team++)
        {
            var left = new List<ushort>();
            foreach (var candidate in candidates)
                if (candidate.Team == team && !left.Contains(candidate.Object))
                    left.Add(candidate.Object);
            for (var chosen = 0; chosen < PerSide && left.Count > 0; chosen++)
            {
                var pick = roll(left.Count);
                if (pick < 0 || pick >= left.Count)
                    throw new ArgumentOutOfRangeException(nameof(roll), pick, $"A roll of {left.Count} gives 0..{left.Count - 1}.");
                objects.Add(left[pick]);
                teams.Add(team);
                left.RemoveAt(pick);
            }
        }
        return new ChestCarriers([.. objects], [.. teams]);
    }

    internal static ChestCarriers Of(byte team, ReadOnlySpan<ushort> objects)
    {
        if (team > 1)
            throw new ArgumentOutOfRangeException(nameof(team), team, "Only team 0 and team 1 carry chests (the neutral force never).");
        if (objects.Length > PerSide)
            throw new ArgumentOutOfRangeException(nameof(objects), objects.Length, $"At most {PerSide} carriers a side.");
        var teams = new byte[objects.Length];
        Array.Fill(teams, team);
        return new ChestCarriers(objects.ToArray(), teams);
    }

    internal bool Carries(ushort authoredObject) => Array.IndexOf(_objects, authoredObject) >= 0;

    /// <summary>
    /// A carrier fell (by any hand): the chest it drops, kind 5 for its side's first, kind 1 for the second; 0 for an object that carries
    /// none or fell already.
    /// </summary>
    internal byte Fell(ushort authoredObject)
    {
        var index = Array.IndexOf(_objects, authoredObject);
        if (index < 0 || _felled[index])
            return 0;
        _felled[index] = true;
        var team = _teams[index];
        return _fallenOf[team]++ == 0 ? RetailItemDrops.WeaponChestKind : RetailItemDrops.GearChestKind;
    }
}
