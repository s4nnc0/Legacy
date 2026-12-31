namespace Legacy.Server.Game;

/// <summary>Extra town NPCs.</summary>
public static class TownOfficerPlacements
{
    public sealed record Placement(int SceneKey, CityCourtyard.General Officer, short X, short Z, byte Heading);

    public static readonly CityCourtyard.General LiuBei = new(15, "Liu Bei", 47);
    public static readonly CityCourtyard.General GuanYu = new(2, "Guan Yu", 42);
    public static readonly CityCourtyard.General ZhangFei = new(3, "Zhang Fei", 43);
    public static readonly CityCourtyard.General ZhaoYun = new(1, "Zhao Yun", 44);
    public static readonly CityCourtyard.General ZhugeLiang = new(11, "Zhuge Liang", 48);
    public static readonly CityCourtyard.General MaChao = new(20, "Ma Chao", 46);
    public static readonly CityCourtyard.General YueYing = new(42, "Yue Ying", 389);

    public static readonly CityCourtyard.General GuanPing = new(46, "Guan Ping", 52);
    public static readonly CityCourtyard.General XingCai = new(47, "Xing Cai", 53);

    public static readonly CityCourtyard.General HuangZhong = new(21, "Huang Zhong", 45);
    public static readonly CityCourtyard.General WeiYan = new(34, "Wei Yan", 50);
    public static readonly CityCourtyard.General JiangWei = new(27, "Jiang Wei", 49);
    public static readonly CityCourtyard.General PangTong = new(35, "Pang Tong", 51);

    // Stand at your chosen location, face the desired direction, stop and type !npcpos.
    private static readonly Placement[] Placements =
    [
        new(0x00030302, LiuBei,     2539, 2151,  65),
        new(0x00030302, ZhugeLiang, 2565, 2157,  64),
        new(0x00030302, ZhaoYun,    2554, 2175,  63),
        new(0x00030302, MaChao,     2467, 2334, 210),
        new(0x00030302, YueYing,    2487, 2412, 182),
        new(0x00030302, ZhangFei,   2247, 2213,  64),
        new(0x00030302, GuanYu,     2249, 2200,  35),
        // Append new officers to keep existing custom entity IDs stable.
        new(0x00030302, XingCai,    2476, 2405, 196),
        new(0x00030302, GuanPing,   2229, 2213, 184),
        new(0x00030302, HuangZhong, 2466, 2347, 212),
        new(0x00030302, WeiYan,     2408, 2254, 196),
        new(0x00030302, JiangWei,   2424, 2261, 193),
        new(0x00030302, PangTong,   2564, 2169,  70),
    ];

    internal static string DescribePosition(GameSessionContext session)
    {
        var pose = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
        return $"NPC position: Scene 0x{session.CurrentSceneKey:X8} | X {pose.X} | Z {pose.Z} | Heading {pose.Heading}";
    }

    internal static IReadOnlyList<CityNpc> Append(int sceneKey, IReadOnlyList<CityNpc> roster)
    {
        if (!TownChat.IsPublicTown(sceneKey) || (sceneKey & 0xFF) is not (2 or 3 or 4 or 8 or 9))
            return roster;
        List<CityNpc>? added = null;
        if (sceneKey == 0x00030302 &&
            roster.FirstOrDefault(npc => npc.EntityId == 0x01010007 &&
                npc.RoleCode == CityNpcRoster.PeachNymphRole) is { } original)
        {
            const int extraNymphId = 0x0101F100;
            if (roster.Any(npc => npc.EntityId == extraNymphId))
                throw new InvalidDataException($"Town NPC entity collision: 0x{extraNymphId:X8}");
            (added ??= []).Add(original with
            {
                EntityId = extraNymphId,
                X = 2102,
                Z = 2190,
                Heading = 88
            });
        }

        for (var index = 0; index < Placements.Length; index++)
        {
            var p = Placements[index];
            if (p.SceneKey != sceneKey) continue;
            var id = checked(0x0101F000 + index);
            if (roster.Any(npc => npc.EntityId == id))
                throw new InvalidDataException($"Town officer entity collision: 0x{id:X8}");
            (added ??= []).Add(new CityNpc(id, p.Officer.Name, p.Officer.NameDelta, 0, p.Officer.Model,
                p.X, p.Z, p.Heading, CityNpcClick.Silent));
        }
        return added is null ? roster : [.. roster, .. added];
    }
}
