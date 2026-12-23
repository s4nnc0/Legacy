using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>The battle's weather.</summary>
public static class BattleWeather
{
    public const byte Clear = 0;
    public const byte Rain = 2;
    public const byte Snow = 3;

    /// <summary>The highest value event 5 carries.</summary>
    public const byte Highest = 4;

    /// <summary>The bootstrap's world byte that holds the weather.</summary>
    public const int WorldByte = 6;

    /// <summary>
    /// The rain items: the rows of item table 6 (LoadData/4003/0000.bin) with 8 in column 12, the Rain Amulet (59) and the six items made
    /// with it whose row keeps that class.
    /// </summary>
    public static IReadOnlyList<ushort> RainItems { get; } = [59, 189, 223, 235, 285, 292, 419];

    /// <summary>The item is one of <see cref="RainItems"/>.</summary>
    public static bool RainItem(ushort item) => item is 59 or 189 or 223 or 235 or 285 or 292 or 419;

    public static string Name(byte weather) => weather switch
    {
        0 => "clear",
        1 => "cloudy",
        2 => "rain",
        3 => "snow",
        4 => "fog",
        _ => $"weather {weather}",
    };

    /// <summary>
    /// The factor on the element's share in thousandths: in rain and snow Fire 0 (the hit keeps its physical damage), Wind and Lightning
    /// 1250, Ice 1500 in snow; else 1000.
    /// </summary>
    public static int SharePermille(int element, byte weather) => weather is Rain or Snow
        ? element switch
        {
            1 => 0,
            2 => weather == Snow ? 1500 : 1000,
            4 or 5 => 1250,
            _ => 1000,
        }
        : 1000;

    /// <summary>The Life a burn takes each 0.25 s: 1 in rain and snow, else <paramref name="fair"/>.</summary>
    public static int BurnLife(byte weather, int fair) => weather is Rain or Snow ? 1 : fair;

    /// <summary>When the rain of <see cref="Configuration.WeatherTestingRule.EventTimed"/> ends, after the battle's start.</summary>
    public static TimeSpan RainEnd(Guid match, int timeLimitSeconds)
    {
        var limit = Math.Max(1, timeLimitSeconds);
        var (low, high) = (limit * 35 / 100, limit * 65 / 100);
        Span<byte> bytes = stackalloc byte[16];
        match.TryWriteBytes(bytes);
        var seed = BinaryPrimitives.ReadUInt32LittleEndian(bytes) ^ BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        return TimeSpan.FromSeconds(low + seed % (uint)(high - low + 1));
    }
}
