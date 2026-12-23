namespace Legacy.Server.Game;

/// <summary>Original file573 greetings and native actor placements.</summary>
public static class OutdoorIntroductionWireCodec
{
    public const int InstructorSelector = 5730108;
    public const int InstructorConstructor = 2010000703;
    public const int InstructorEntity = 0x02000046;

    public static int RulerSelector(HouseRulerCatalog ruler) => ruler switch
    {
        HouseRulerCatalog.CaoCao => 5730139,
        HouseRulerCatalog.LuBu => 5730140,
        HouseRulerCatalog.LiuBei => 5730141,
        HouseRulerCatalog.SunJian => 5730142,
        HouseRulerCatalog.SunQuan => 5730143,
        HouseRulerCatalog.DongZhuo => 5730144,
        HouseRulerCatalog.YuanShao => 5730145,
        HouseRulerCatalog.SunCe => 5730146,
        HouseRulerCatalog.MaChao => 5730192,
        HouseRulerCatalog.CaoPi => 5730109,
        _ => throw new ArgumentOutOfRangeException(nameof(ruler))
    };

    public static byte[] BuildRulerStart(HouseRulerCatalog ruler)
        => ClientScriptArguments.BuildStartWithEntity(RulerSelector(ruler), 1, GameWireCodec.PlayerEntityId);

    public static byte[] BuildInstructorStart()
        => ClientScriptArguments.BuildStartWithEntity(InstructorSelector, 1, GameWireCodec.PlayerEntityId);
}
