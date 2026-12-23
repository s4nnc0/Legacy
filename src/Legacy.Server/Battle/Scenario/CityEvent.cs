namespace Legacy.Server.Battle.Scenario;

/// <summary>The events of a city quest's battle that end it before its time limit, and their lines.</summary>
internal sealed record CityEvent(
    ushort[] PlaceObjects,
    ushort[] PlaceNames,
    ushort LeaderName,
    IReadOnlyDictionary<ushort, ushort> TouchLines,
    IReadOnlyDictionary<ushort, ushort> FallLines,
    byte[] Draws,
    ushort StartBalloon,
    ushort StartBanner,
    ushort Objective,
    ushort ChiefsRemain,
    ushort LeaderFirstHit,
    ushort[] SuccessBalloons,
    ushort SuccessBanner,
    ushort LeaderFell,
    ushort TimeUp,
    ushort TeamOneName)
{
    /// <summary>The bank's first leader selector of the officers (prototype 30 → 278).</summary>
    internal const ushort FirstSelector = 278;

    /// <summary>The model row of selector <see cref="FirstSelector"/>.</summary>
    internal const ushort FirstModelRow = 2277;

    /// <summary>The officers' first prototype (object 259 → prototype 30).</summary>
    internal const ushort FirstPrototype = 30;

    /// <summary>The world's pair of the first officer prototype (pair 0 the Instructor's, pair 1 NPC row 0's).</summary>
    internal const int FirstPair = 2;

    /// <summary>The number of chiefs whose fall ends the battle (every officer but A Zhi).</summary>
    internal int Chiefs => PlaceObjects.Length - 1;

    /// <summary>
    /// The names of the places #1..#5 for draw <paramref name="k"/> (1..5): A Zhi on place k, the chief of place k on place #1.
    /// </summary>
    internal ushort[] NamesOf(int k)
    {
        if (k < 1 || k > PlaceObjects.Length)
            throw new ArgumentOutOfRangeException(nameof(k), $"A draw of 1..{PlaceObjects.Length}.");
        var names = (ushort[])PlaceNames.Clone();
        (names[0], names[k - 1]) = (names[k - 1], names[0]);
        return names;
    }

    internal static CityEvent RectifiedSon { get; } = new(
        PlaceObjects: [263, 262, 260, 261, 259],
        PlaceNames: [17, 16, 14, 15, 13],
        LeaderName: 17,
        // Du Qing #1, Guo Yan #2, Tian Jie #2, Lu Yan #4, A Zhi #4.
        TouchLines: new Dictionary<ushort, ushort> { [13] = 1, [14] = 2, [15] = 2, [16] = 4, [17] = 4 },
        // Lu Yan #5, Guo Yan #7, Du Qing #5, Tian Jie #5.
        FallLines: new Dictionary<ushort, ushort> { [16] = 5, [14] = 7, [13] = 5, [15] = 5 },
        Draws: [1, 2, 3, 5],
        StartBalloon: 19,
        StartBanner: 0,
        Objective: 22,
        ChiefsRemain: 3,
        LeaderFirstHit: 8,
        SuccessBalloons: [9, 10],
        SuccessBanner: 11,
        LeaderFell: 12,
        TimeUp: 20,
        TeamOneName: 18);
}
