namespace Legacy.Server.Battle.Scenario;

/// <summary>The authored layout of a city quest's battle, one a quest.</summary>
internal static partial class CityQuestCapf
{
    /// <summary>One city quest's layout.</summary>
    internal sealed class Layout(ushort task, Row player, Row[] opening, TroopsBase[] bases, QuestBattleBases.Base[] worldBases, ushort[] neverSent)
    {
        private Dictionary<ushort, (Row Row, Kind Kind, int Base)>? _units;

        /// <summary>The quest (the task of the battle).</summary>
        public ushort Task { get; } = task;

        /// <summary>The player: participant 0 of team 0 (its object, prototype 230, place and heading).</summary>
        public Row Player { get; } = player;

        /// <summary>The groups of byte 18 = 0 of the enemy team, on the field from the start.</summary>
        public Row[] Opening { get; } = opening;

        /// <summary>The bases whose garrisons come out when the player nears them, in their place order.</summary>
        public TroopsBase[] Bases { get; } = bases;

        /// <summary>The eleven bases of the 02:06 world (owner, attribute, type), in their place order.</summary>
        public QuestBattleBases.Base[] WorldBases { get; } = worldBases;

        /// <summary>The objects of byte 18 = 1 that are never sent.</summary>
        public ushort[] NeverSent { get; } = neverSent;

        /// <summary>The line of the first base the player takes, or none.</summary>
        public ushort? TakenText { get; init; }

        /// <summary>
        /// The officers on the field from the start, never sent off nor brought back (quest 7: 259..263); none for quest 1.
        /// </summary>
        public Row[] Officers { get; init; } = [];

        /// <summary>
        /// The events that end the battle and their lines (quest 7), or null for a battle that runs to its time limit (quest 1).
        /// </summary>
        public CityEvent? Event { get; init; }

        public bool IsOfficer(ushort authored) => Array.Exists(Officers, row => row.Object == authored);

        /// <summary>
        /// The row of <paramref name="authored"/> among every group this layout fields, with its kind and base (−1 for an opening group).
        /// </summary>
        public bool TryUnit(ushort authored, out Row row, out Kind kind, out int baseIndex)
        {
            if ((_units ??= BuildUnits()).TryGetValue(authored, out var unit))
            {
                (row, kind, baseIndex) = unit;
                return true;
            }
            (row, kind, baseIndex) = (default, Kind.Opening, -1);
            return false;
        }

        /// <summary>Every object this layout may field.</summary>
        public IReadOnlyCollection<ushort> Fielded => (_units ??= BuildUnits()).Keys;

        private Dictionary<ushort, (Row, Kind, int)> BuildUnits()
        {
            var units = new Dictionary<ushort, (Row, Kind, int)>();
            foreach (var row in Opening)
                units.Add(row.Object, (row, Kind.Opening, -1));
            foreach (var row in Officers)
                units.Add(row.Object, (row, Kind.Officer, -1));
            for (var index = 0; index < Bases.Length; index++)
            {
                foreach (var unit in Bases[index].Garrison)
                    units.Add(unit.Object, (unit, Kind.Garrison, index));
                foreach (var squad in Bases[index].Ring)
                    units.Add(squad.Object, (squad, Kind.Ring, index));
            }
            return units;
        }
    }

    // Lazy: the tables of the partial files are initialized in no fixed order.
    private static Layout? _gatheringIronLayout;

    /// <summary>Quest 1's layout (CAPF 168).</summary>
    internal static Layout GatheringIronLayout => _gatheringIronLayout ??= new(1, GatheringIronPlayer, GatheringIronOpening, GatheringIronTroopsBases,
        GatheringIronBases, GatheringIronNeverSent) { TakenText = QuestMissionRuntime.CityBaseTaken };

    /// <summary>The layout of the city quest <paramref name="task"/>; false for a task that has none.</summary>
    internal static bool TryLayout(ushort task, out Layout layout)
    {
        layout = task == GatheringIronLayout.Task ? GatheringIronLayout : task == RectifiedSonLayout.Task ? RectifiedSonLayout : null!;
        return layout is not null;
    }
}
