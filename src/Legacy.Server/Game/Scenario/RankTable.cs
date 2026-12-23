namespace Legacy.Server.Game.Scenario;

public static class RankTable
{
    public const uint Highest = 99_999_999;

    /// <summary>The Honor each Status 0..20 starts at.</summary>
    private static readonly uint[] Starts =
    [
        0, 20, 50, 100, 200, 500, 1_000, 2_000, 3_000, 5_000, 7_000, 10_000, 15_000, 20_000, 30_000, 50_000, 70_000, 100_000, 200_000,
        500_000, 1_000_000,
    ];

    /// <summary>The Status values the table has (0..20).</summary>
    public static int Count => Starts.Length;

    /// <summary>The Honor <paramref name="status"/> starts at (a Status above 20 as 20).</summary>
    public static uint StartOf(byte status) => Starts[Math.Min(status, (byte)(Starts.Length - 1))];

    public static (uint Start, uint Next) Band(byte status, uint current)
    {
        var row = Math.Min((int)status, Starts.Length - 1);
        var next = row + 1 < Starts.Length ? Starts[row + 1] : Highest;
        var start = Math.Min(Starts[row], current);
        return (start, next);
    }

    public static bool Drawable(uint current, uint start, uint next) => current >= start && next > start;

    /// <summary>The check of a blob that carries the Honor bar: <see cref="ArgumentException"/> when it would divide by zero.</summary>
    public static void CheckBar(SettlementBlob blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if ((blob.CurrentHonor | blob.RankStartHonor | blob.NextRankHonor) == 0)
            return;
        if (!Drawable(blob.CurrentHonor, blob.RankStartHonor, blob.NextRankHonor))
            throw new ArgumentException($"The Honor bar {blob.CurrentHonor} / {blob.RankStartHonor} / {blob.NextRankHonor} divides by zero " +
                "(the current not below it).", nameof(blob));
    }
}
