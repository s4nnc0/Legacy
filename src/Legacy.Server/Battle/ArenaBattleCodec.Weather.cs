namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>S2C event 5: the battle's weather.</summary>
    public const int WeatherEventId = 5;

    public static Events Weather(Events events, byte weather) =>
        weather <= BattleWeather.Highest ? events.Add((WeatherEventId, 7), (weather, 3))
            : throw new ArgumentOutOfRangeException(nameof(weather));
}
