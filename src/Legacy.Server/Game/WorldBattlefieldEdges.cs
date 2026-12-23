namespace Legacy.Server.Game;

/// <summary>
/// The two cities each world battlefield lies between, as the client draws its roads (layout rows 0x11FC + 2 × i and + 1, atlas
/// LoadData/4004/00004002.bin).
/// </summary>
public static class WorldBattlefieldEdges
{
    public const int BattlefieldCount = 41;

    private static readonly byte[] Cities =
    [
        0, 1, // 0 Di Dao: Wu Wei – Tian Shui
        1, 5, // 1 Wu Zhang Plains
        1, 2,
        2, 5, // 3 Yang Ping Gate
        2, 3, // 4 Jia Meng Gate
        2, 6,
        3, 4,
        3, 6,
        6, 13,
        13, 7,
        7, 14, // 10 Ling Ling: Wu Ling – Chang Sha
        5, 8,
        5, 9, // 12 Han Gu Gate
        8, 9,
        8, 16,
        10, 11,
        11, 12,
        12, 13, // 17 Chang Ban: Xiang Yang – Jiang Ling
        13, 14,
        8, 22,
        9, 17, // 20 Hu Lao Gate
        9, 19,
        10, 19,
        10, 20,
        13, 21,
        14, 21,
        16, 22,
        17, 22,
        17, 18,
        18, 19,
        19, 20, // 30 Qiao: Xu Chang – Shou Chun
        20, 24,
        24, 25, // 32 Ru Xu Kou: He Fei – Dan Yang
        25, 26,
        21, 26,
        26, 27,
        22, 29,
        17, 28,
        23, 28,
        24, 23, // 39 Peng Castle: He Fei – Xia Pi
        15, 27,
    ];

    /// <summary>The cities of the battlefield's two road arms; false for an id that is not a world battlefield.</summary>
    public static bool TryGet(byte battlefield, out byte first, out byte second)
    {
        (first, second) = (0, 0);
        if (battlefield >= BattlefieldCount)
            return false;
        (first, second) = (Cities[battlefield * 2], Cities[battlefield * 2 + 1]);
        return true;
    }
}
