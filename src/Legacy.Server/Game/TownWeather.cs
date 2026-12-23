using System.Diagnostics;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The town's clock, seasons and weather (testing.townWeather).</summary>
public static class TownWeather
{
    private const bool TestMode = false;
    public const int TestSeconds = 45;
    public const int WeatherWindowMinutes = 30;
    public const int RainMinMinutes = 8;
    public const int RainMaxMinutes = 12;
    // Combined showcase: 5 real minutes per game day; normal: 2 real hours.
    public static ushort ClockRate => SeasonTestMode ? (ushort)1200 : (ushort)50;
    private const bool IndependentSeasons = true;
    private const bool SeasonTestMode = false;
    public const int SeasonTestSeconds = 300;
    public const int SeasonGameDays = 2; // 2 game days = 4 real hours
    /// <summary>Rounds of the four seasons before the day starts over: the last day, 360 × 179 + 376, fits the u16 day.</summary>
    public const int SeasonRounds = 180;
    private const byte Clear = 0;
    private const byte Rain = 2;
    // The order the showcase rotation (TestMode) walks the five weather values in.
    private static ReadOnlySpan<byte> WeatherKinds => [1, 0, 2, 3, 4];

    private static StrongBox<DateTimeOffset>? _started;

    internal static Func<DateTimeOffset>? ProcessStartHook { get; set; }

    /// <summary>True under cycle: 79:01 after a heartbeat and the time fields of 03:01 come from this schedule.</summary>
    public static bool Enabled => Rule == TownWeatherTestingRule.Cycle;

    /// <summary>The anchor of the clock: the process start (local time), or the time of <see cref="Use"/> when it cannot be read.</summary>
    internal static DateTimeOffset Started => Volatile.Read(ref _started)?.Value ?? default;

    // Use the process start, not the first login.
    private static DateTimeOffset GetProcessStart()
    {
        if (ProcessStartHook is { } source)
            return source();
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime);
    }

    public readonly record struct Snapshot(ushort Day, ushort Minute, byte Weather, long Phase)
    {
        public int PackedTime => (Day << 16) | Minute;
    }

    public static Snapshot Current() => At(DateTimeOffset.UtcNow);

    /// <summary>The schedule at <paramref name="now"/>.</summary>
    internal static Snapshot At(DateTimeOffset now)
    {
        var started = Started;
        var elapsed = Math.Max(0, (now - started).TotalMilliseconds);
        var minutes = started.Hour * 60 + started.Minute + (long)(elapsed / (250000.0 / ClockRate));
        bool rotation = TestMode || SeasonTestMode, seasons = IndependentSeasons, seasonTest = SeasonTestMode;
        long phase;
        byte weather;
        if (rotation)
        {
            phase = (long)(elapsed / (TestSeconds * 1000.0));
            weather = WeatherKinds[(int)(phase % WeatherKinds.Length)];
        }
        else
        {
            // All sessions independently calculate the same UTC weather window.
            var windowTicks = TimeSpan.TicksPerMinute * WeatherWindowMinutes;
            var ticks = now.UtcDateTime.Ticks;
            var window = ticks / windowTicks;
            var offset = ticks % windowTicks;
            var random = new Random(SeedOf(window));
            var roll = random.Next(100);
            byte selected = roll switch
            {
                < 30 => 0,
                < 50 => 1,
                < 75 => 3,
                < 90 => 2,
                _ => 4,
            };
            var duration = random.Next(RainMinMinutes, RainMaxMinutes + 1);
            var rainEnded = selected == Rain && offset >= duration * TimeSpan.TicksPerMinute;
            weather = rainEnded ? Clear : selected;
            phase = window * 2 + (rainEnded ? 1 : 0);
        }
        var gameDay = minutes / 1440;
        var day = (ushort)gameDay;
        if (seasons)
        {
            // Each season lasts two full game days (four real hours).
            var season = seasonTest
                ? (byte)((long)(elapsed / (SeasonTestSeconds * 1000.0)) % 4)
                : (byte)((gameDay / SeasonGameDays) % 4);
            var first = season switch
            {
                0 => 105,
                1 => 195,
                2 => 285,
                _ => 375, // Winter, 1/16 of the next year
            };
            day = seasonTest
                ? (ushort)(first % 360)
                : (ushort)(360 * (gameDay / (SeasonGameDays * 4) % SeasonRounds) + first + gameDay % SeasonGameDays);
        }
        return new(day, (ushort)(minutes % 1440), weather, phase);
    }

    /// <summary>The seed of a weather window.</summary>
    internal static int SeedOf(long window)
    {
        var z = unchecked(((ulong)window ^ 0x53A791UL) + 0x9E3779B97F4A7C15UL);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        z ^= z >> 31;
        return unchecked((int)(z ^ (z >> 32)));
    }

    /// <summary>The season the client gives <paramref name="day"/>.</summary>
    public static string SeasonOf(ushort day) => (day % 360) switch
    {
        >= 60 and < 150 => "spring",
        >= 150 and < 240 => "summer",
        >= 240 and < 330 => "autumn",
        _ => "winter",
    };

    // Only known public outdoor districts in the supplied scene routes.
    private static bool IsOutdoor(int key) =>
        ((key & ~0xFF) is 0x00030100 or 0x00030200 or 0x00030300 or 0x00031E00)
        && ((key & 0xFF) is 2 or 3 or 4 or 8 or 9);

    /// <summary>The weather and the day a connection's client was last given, by 03:01 or by 79:01.</summary>
    private sealed record Delivery(byte Weather, ushort Day);

    private static class Deliveries
    {
        public static readonly ConditionalWeakTable<GameSessionContext, Delivery> Table = new();
    }

    /// <summary>The snapshot 03:01 carries (cycle).</summary>
    public static Snapshot ForRoomState(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var state = Current();
        if (session.AccountId > 0 && session.CharacterId > 0)
            Deliveries.Table.AddOrUpdate(session, new Delivery(state.Weather, state.Day));
        return state;
    }

    public static byte[]? UpdateForHeartbeat(GameSessionContext session)
    {
        if (!Enabled || session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0)
            return null;
        // A closed scene gets no 79:01.
        if (!IsOutdoor(session.CurrentSceneKey))
            return null;
        var state = Current();
        bool seasons = IndependentSeasons, seasonTest = SeasonTestMode;
        if (!seasonTest && Deliveries.Table.TryGetValue(session, out var delivery) &&
            delivery.Weather == state.Weather &&
            (!seasons || delivery.Day == state.Day)) return null;
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(0x7901);
        writer.WriteUInt16(state.Day);
        writer.WriteUInt16(state.Minute);
        writer.WriteUInt16(ClockRate);
        writer.WriteByte(0);
        writer.WriteByte(state.Weather);
        writer.WriteByte(state.Weather);
        var packet = writer.ToArray();
        Deliveries.Table.AddOrUpdate(session, new Delivery(state.Weather, state.Day));
        var seasonName = seasons ? SeasonOf(state.Day) : "native";
        ConsoleLog.Info($"Game[{session.ConnectionId}] Town weather: 79:01 phase {state.Phase}, weather {state.Weather}, day {state.Day}, minute {state.Minute}, season {seasonName}.");
        return packet;
    }

    /// <summary>The rule of every heartbeat and 03:01 afterwards (testing.townWeather, set once at start in both roles).</summary>
    public static TownWeatherTestingRule Rule => RuleHolder.Value;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(TownWeatherTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.townWeather must be off or cycle; the configuration gives {rule:D}.");
        if (rule == TownWeatherTestingRule.Cycle)
        {
            DateTimeOffset started;
            try
            {
                started = GetProcessStart();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                started = DateTimeOffset.Now;
                ConsoleLog.Warning($"Town weather: the process start could not be read ({exception.GetType().Name}: {exception.Message}); " +
                    $"the clock starts at {started:yyyy-MM-dd HH:mm:ss zzz}, the time the rule was set.");
            }
            Volatile.Write(ref _started, new StrongBox<DateTimeOffset>(started));
        }
        RuleHolder.Value = rule;
    }

    /// <summary>The start line of testing.townWeather.</summary>
    public static string StartLine(TownWeatherTestingRule rule) =>
        $"Town weather: {rule} (" + (rule == TownWeatherTestingRule.Cycle
            ? $"79:01 after a heartbeat in a town's outdoor scene when the weather or the day differs from what the connection was " +
              $"last given; one weather per {WeatherWindowMinutes}-minute window of UTC time: clear 30 %, cloudy 20 %, snow 25 %, " +
              $"rain 15 % for {RainMinMinutes}..{RainMaxMinutes} min, fog 10 %; a game day two real hours, a season {SeasonGameDays} " +
              "game days from day 105 (spring), 195 (summer), 285 (autumn) and 375 (winter, 1/16 of the next year), each round 360 " +
              "days later; 03:01 carries the day, the minute, the clock rate and the weather"
            : "no 79:01; 03:01 carries the usual time bytes") + ").";

    private static class RuleHolder
    {
        public static volatile TownWeatherTestingRule Value;
    }
}
