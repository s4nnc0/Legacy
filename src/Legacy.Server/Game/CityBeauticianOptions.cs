namespace Legacy.Server.Game;

/// <summary>The option codes the Beauty Treatment editor offers.</summary>
public static class CityBeauticianOptions
{
    private static readonly int[] Male =
    [
        .. Range(10080, 10114), 10162,
        .. Range(20000, 20003),
        .. Range(30000, 30013),
        .. Range(40001, 40013),
        .. Range(50001, 50018),
    ];

    private static readonly int[] Female =
    [
        .. Range(11115, 11139), 11172,
        .. Range(21000, 21003),
        .. Range(31000, 31013),
        .. Range(41001, 41011),
        .. Range(51001, 51018),
    ];

    public static IReadOnlyList<int> For(byte gender) => gender == 0 ? Male : Female;

    public static bool IsOffered(byte gender, int code) => Array.IndexOf(gender == 0 ? Male : Female, code) >= 0;

    private static IEnumerable<int> Range(int first, int last) => Enumerable.Range(first, last - first + 1);
}
