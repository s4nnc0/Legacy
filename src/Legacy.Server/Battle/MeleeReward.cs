using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The objective of a Melee battle (room wire 112; <see cref="ArenaRules.Objective"/>).</summary>
public enum MeleeRewardObjective
{
    /// <summary>The Confront (wire 112 = 5, or no objective).</summary>
    Confront,

    /// <summary>Suppress Enemy or Suppress All (0 / 3).</summary>
    Capture,

    /// <summary>2,000 or 3,000 K.O.s (2 / 4).</summary>
    Defeat,
}

public static class MeleeReward
{
    /// <summary>The most players of one team (Team = Index % 2 of eight roles).</summary>
    public const int TeamSize = 4;

    public const byte NoviceTier = 2;

    /// <summary>The largest rank byte 13:02 +56 the client reads.</summary>
    public const int MaximumRank = 3;

    /// <summary>The smallest Honor of a battle other than a Mock Battle.</summary>
    public const int MinimumHonor = 1;

    public sealed record Cell(bool Victory, int A, int B, int[] ByPlace);

    /// <summary>The 40 cells, wins first, a 1..4, b 0..4 (the index <see cref="IndexOf"/>).</summary>
    public static IReadOnlyList<Cell> Cells { get; } =
    [
        new(true, 1, 0, [5]),
        new(true, 1, 1, [9]),
        new(true, 1, 2, [9]),
        new(true, 1, 3, [9]),
        new(true, 1, 4, [14]),
        new(true, 2, 0, [5, 3]),
        new(true, 2, 1, [5, 3]),
        new(true, 2, 2, [9, 9]),
        new(true, 2, 3, [9, 9]),
        new(true, 2, 4, [14, 13]),
        new(true, 3, 0, [5, 3, 3]),
        new(true, 3, 1, [5, 3, 3]),
        new(true, 3, 2, [9, 9, 9]),
        new(true, 3, 3, [14, 13, 11]),
        new(true, 3, 4, [14, 13, 11]),
        new(true, 4, 0, [5, 3, 3, 3]),
        new(true, 4, 1, [5, 3, 3, 3]),
        new(true, 4, 2, [9, 9, 9, 9]),
        new(true, 4, 3, [14, 13, 11, 9]),
        new(true, 4, 4, [14, 13, 11, 9]),
        new(false, 1, 0, [5]),
        new(false, 1, 1, [5]),
        new(false, 1, 2, [5]),
        new(false, 1, 3, [5]),
        new(false, 1, 4, [9]),
        new(false, 2, 0, [5, 4]),
        new(false, 2, 1, [5, 4]),
        new(false, 2, 2, [5, 4]),
        new(false, 2, 3, [5, 4]),
        new(false, 2, 4, [9, 8]),
        new(false, 3, 0, [5, 4, 4]),
        new(false, 3, 1, [5, 4, 4]),
        new(false, 3, 2, [5, 4, 4]),
        new(false, 3, 3, [9, 8, 7]),
        new(false, 3, 4, [9, 8, 7]),
        new(false, 4, 0, [5, 4, 4, 4]),
        new(false, 4, 1, [5, 4, 4, 4]),
        new(false, 4, 2, [5, 4, 4, 4]),
        new(false, 4, 3, [9, 8, 7, 5]),
        new(false, 4, 4, [9, 8, 7, 5]),
    ];

    /// <summary>The index of the cell of a and b (each brought into 1..4 and 0..4 first).</summary>
    public static int IndexOf(bool victory, int a, int b) =>
        (victory ? 0 : TeamSize * (TeamSize + 1)) + (Math.Clamp(a, 1, TeamSize) - 1) * (TeamSize + 1) + Math.Clamp(b, 0, TeamSize);

    public static Cell CellOf(bool victory, int a, int b) => Cells[IndexOf(victory, a, b)];

    /// <summary>A Melee Honor within 1..255.</summary>
    public static int Bounded(int honor) => Math.Clamp(honor, MinimumHonor, BattleReward.MaximumHonor);

    /// <summary>The Honor of place <paramref name="place"/> (1 is the best) in the cell of a and b.</summary>
    public static int Of(bool victory, int a, int b, int place)
    {
        var list = CellOf(victory, a, b).ByPlace;
        return Bounded(list[Math.Clamp(place, 1, list.Length) - 1]);
    }

    /// <summary>The objective of room wire 112.</summary>
    public static MeleeRewardObjective ObjectiveOf(byte? objective) => objective switch
    {
        MeleeObjectives.SuppressEnemy or MeleeObjectives.SuppressAll => MeleeRewardObjective.Capture,
        MeleeObjectives.Defeat2000 or MeleeObjectives.Defeat3000 => MeleeRewardObjective.Defeat,
        _ => MeleeRewardObjective.Confront,
    };

    /// <summary>A Results row's counters that place it in its team: Commanders Defeated (+51), K.O.s (+49), Withdrawals (+52).</summary>
    public readonly record struct Standing(int Commanders, int Knockouts, int Withdrawals);

    public static bool Ahead(Standing one, Standing other) =>
        one.Commanders != other.Commanders ? one.Commanders > other.Commanders :
        one.Knockouts != other.Knockouts ? one.Knockouts > other.Knockouts :
        one.Withdrawals < other.Withdrawals;

    /// <summary>
    /// The place of each row of one team: 1 + the rows of the team strictly ahead of it, so equal keys share a place (1, 1, 3).
    /// </summary>
    public static int[] Places(IReadOnlyList<Standing> team)
    {
        ArgumentNullException.ThrowIfNull(team);
        var places = new int[team.Count];
        for (var index = 0; index < team.Count; index++)
        {
            var place = 1;
            for (var other = 0; other < team.Count; other++)
                if (other != index && Ahead(team[other], team[index]))
                    place++;
            places[index] = place;
        }
        return places;
    }

    /// <summary>
    /// The place of each row of one team counted among the rows with a receipt only (the players of the team who have a row, the same set
    /// as <c>a</c>).
    /// </summary>
    public static int[] Places(IReadOnlyList<Standing> team, IReadOnlyList<bool> receipted)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(receipted);
        if (receipted.Count != team.Count)
            throw new ArgumentException("One receipt flag per row.", nameof(receipted));
        var places = new int[team.Count];
        for (var index = 0; index < team.Count; index++)
        {
            var place = 1;
            for (var other = 0; other < team.Count; other++)
                if (other != index && receipted[other] && Ahead(team[other], team[index]))
                    place++;
            places[index] = place;
        }
        return places;
    }

    /// <summary>The rank byte 13:02 +56 of a place: place − 1 within the client's 0..3.</summary>
    public static byte Rank(int place) => (byte)Math.Clamp(place - 1, 0, MaximumRank);
}
