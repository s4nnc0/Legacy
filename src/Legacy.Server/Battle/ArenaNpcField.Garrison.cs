using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    public const int ApproachMargin = 15;
    public const int GarrisonPinRadius = 45;
    public const int GarrisonEvictionsPerStep = 40;
    public const int GarrisonFloor = 5;
    public const int CrowdPlayers = 4;
    public const int CrowdSquads = 2;
    public const int RetiresPerPacket = 40;

    /// <summary>The team (0 / 1) of each player, in the order of the places given to <see cref="Stream"/>.</summary>
    public Func<IReadOnlyList<int>>? PlayerTeams { get; set; }

    private bool GarrisonFirst => _streaming == NpcStreamingTestingRule.Garrison;

    /// <summary>The match sends this field's event 33s packed (<see cref="PackedRetires"/>).</summary>
    public bool PacksRetires => GarrisonFirst;

    /// <summary>The pin radius of a quiet group under the rule; a garrison that asks takes from beyond the narrower one.</summary>
    public static int PinRadiusFor(NpcStreamingTestingRule rule) => rule == NpcStreamingTestingRule.Garrison ? GarrisonPinRadius : PinRadius;

    /// <summary>
    /// The enemy or neutral base whose cell with <see cref="ApproachMargin"/> holds the place, the one whose centre is nearest, or −1.
    /// </summary>
    private int BaseNear((int X, int Z) place, int team)
    {
        var best = -1;
        var bestDistance = long.MaxValue;
        for (var index = 0; index < _bases.Length; index++)
        {
            var state = _bases[index];
            if (team is 0 or 1 && state.Owner == team + 1)
                continue;
            var definition = state.Definition;
            if (place.X < definition.CellX * 50 - ApproachMargin || place.X > definition.CellX * 50 + 50 + ApproachMargin ||
                place.Z < definition.CellZ * 50 - ApproachMargin || place.Z > definition.CellZ * 50 + 50 + ApproachMargin)
                continue;
            var dx = (long)place.X - (definition.CellX * 50 + 25);
            var dz = (long)place.Z - (definition.CellZ * 50 + 25);
            if (dx * dx + dz * dz < bestDistance)
                (best, bestDistance) = (index, dx * dx + dz * dz);
        }
        return best;
    }

    /// <summary>The teams of the players, or −1 each when the match gave none.</summary>
    private IReadOnlyList<int> TeamsOf(int players)
    {
        var teams = PlayerTeams?.Invoke();
        return teams is not null && teams.Count == players ? teams : Enumerable.Repeat(-1, players).ToArray();
    }

    /// <summary>With more than <see cref="CrowdPlayers"/> players a garrison asks only its key units and a few squads.</summary>
    private static List<Group> Crowded(List<Group> garrison, int players)
    {
        if (players <= CrowdPlayers)
            return garrison;
        var squads = 0;
        return garrison.Where(group => IsKey(group.Source.Role) || squads++ < CrowdSquads).ToList();
    }

    /// <summary>Event 33 for each retired role, at most <see cref="RetiresPerPacket"/> to a packet.</summary>
    public static IEnumerable<byte[]> PackedRetires(int sequence, IReadOnlyList<byte> retired)
    {
        for (var start = 0; start < retired.Count; start += RetiresPerPacket)
        {
            var events = new ArenaBattleCodec.Events();
            for (var index = start; index < Math.Min(retired.Count, start + RetiresPerPacket); index++)
                events.Add((33, 7), (retired[index], 7));
            yield return events.Build(sequence);
        }
    }
}
