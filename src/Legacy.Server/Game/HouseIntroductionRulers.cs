namespace Legacy.Server.Game;

public static class HouseIntroductionRulers
{
    public static bool TryGet(byte force, out HouseRulerCatalog ruler)
    {
        ruler = force switch
        {
            1 or 5 => HouseRulerCatalog.CaoCao,
            2 or 8 => HouseRulerCatalog.SunQuan,
            3 or 9 => HouseRulerCatalog.LiuBei,
            6 => HouseRulerCatalog.SunJian,
            7 => HouseRulerCatalog.SunCe,
            10 => HouseRulerCatalog.DongZhuo,
            11 => HouseRulerCatalog.LuBu,
            12 => HouseRulerCatalog.YuanShao,
            13 => HouseRulerCatalog.CaoPi,
            20 => HouseRulerCatalog.MaChao,
            _ => 0
        };
        return ruler != 0;
    }
}
