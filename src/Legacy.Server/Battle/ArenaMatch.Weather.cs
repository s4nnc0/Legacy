using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The rule of every match created afterwards (testing.weather, set once at start).</summary>
    public static void UseWeatherRule(WeatherTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.weather must be off, bootstrap, event, eventTimed or randomCycle.");
        WeatherRule = rule;
    }

    public static WeatherTestingRule WeatherRule { get; private set; } = WeatherTestingRule.Off;

    /// <summary>The rule of every match created afterwards (testing.weatherDamage, set once at start).</summary>
    public static void UseWeatherDamageRule(WeatherDamageTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.weatherDamage must be off or multiplier.");
        WeatherDamageRule = rule;
    }

    public static WeatherDamageTestingRule WeatherDamageRule { get; private set; } = WeatherDamageTestingRule.Off;

    private readonly WeatherTestingRule _weatherRule = WeatherRule;
    private readonly WeatherDamageTestingRule _weatherDamage = WeatherDamageRule;

    /// <summary>This match decides its weather.</summary>
    private bool WeatherOn => _weatherRule != WeatherTestingRule.Off;

    /// <summary>This match tells its weather with event 5 in the population answers.</summary>
    private bool WeatherEvent => _weatherRule is WeatherTestingRule.Event or WeatherTestingRule.EventTimed or WeatherTestingRule.RandomCycle;

    /// <summary>This match ends its rain once (event 5 = 0).</summary>
    private bool WeatherTimed => _weatherRule is WeatherTestingRule.EventTimed or WeatherTestingRule.RandomCycle;

    /// <summary>This match's weather changes the element's share and the burn.</summary>
    private bool WeatherDamageOn => _weatherDamage != WeatherDamageTestingRule.Off;

    /// <summary>The weather lines a match writes at most after its first one (queued, written after the match lock).</summary>
    public const int WeatherTraceLines = 24;

    /// <summary>RandomCycle: the weights of the drawn weather, in the order of <see cref="CycleWeathers"/>.</summary>
    // Relative weights out of 200: 30%, 20%, 22.5%, 22.5%, 5%.
    private const int ClearChance = 60;
    private const int CloudyChance = 40;
    private const int RainChance = 45;
    private const int SnowChance = 45;
    private const int FogChance = 10;
    private static readonly int[] CycleWeights = [ClearChance, CloudyChance, RainChance, SnowChance, FogChance];

    /// <summary>The weathers of <see cref="CycleWeights"/>: 0 clear, 1 cloudy, 2 rain, 3 snow, 4 fog (event 5's values).</summary>
    private static readonly byte[] CycleWeathers = [0, 1, 2, 3, 4];

    /// <summary>The seasons of configuration byte 15: 0..3, the four the town's own season takes.</summary>
    private static readonly byte[] CycleSeasons = [0, 1, 2, 3];

    /// <summary>The times of day of world byte 7: 0..5, 5 the night.</summary>
    private static readonly byte[] CycleTimes = [0, 1, 2, 3, 4, 5];

    private byte _cycleSeason;
    private byte _cycleTime;

    /// <summary>The random of a randomCycle draw.</summary>
    private Random CycleRandom() => BattleAiSeeds.On ? new Random(Id.GetHashCode()) : Random.Shared;

    /// <summary>
    /// One randomCycle draw, in this order: the season, the time of day, then the weather (rain without a draw when a participant carries a
    /// rain item).
    /// </summary>
    private static (byte Season, byte Time, byte Weather) CycleDraw(Random random, bool rainItem)
    {
        var season = CycleSeasons[random.Next(CycleSeasons.Length)];
        var time = CycleTimes[random.Next(2) == 0 ? random.Next(CycleTimes.Length - 1) : CycleTimes.Length - 1];
        return (season, time, rainItem ? BattleWeather.Rain : PickCycleWeather(random));
    }

    private static byte PickCycleWeather(Random random)
    {
        var total = 0;
        for (var i = 0; i < CycleWeights.Length; i++)
            total += CycleWeights[i];
        if (total <= 0) throw new InvalidOperationException("RandomCycle needs positive weather weights.");
        var roll = random.Next(total);
        for (var i = 0; i < CycleWeights.Length; i++)
        {
            if (roll < CycleWeights[i]) return CycleWeathers[i];
            roll -= CycleWeights[i];
        }
        throw new InvalidOperationException("RandomCycle weather weights are invalid.");
    }

    private byte _weather;
    private TimeSpan _weatherEnd;
    private bool _weatherEnded;
    private int _weatherPopulations;
    private int _weatherEndSeats;
    private int _weatherLines;

    /// <summary>The Life a burn takes each 0.25 s in this match's weather now.</summary>
    private int WeatherBurnLife => BattleWeather.BurnLife(_weather, BurnLife);

    /// <summary>The burn takes less than in fair weather now (its start line names the weather).</summary>
    private bool WeatherBurnSlow => WeatherDamageOn && WeatherBurnLife != BurnLife;

    /// <summary>The start line of testing.weather and testing.weatherDamage.</summary>
    public static string WeatherStartLine(WeatherTestingRule weather, WeatherDamageTestingRule damage, ElementDamageTestingRule elementDamage,
        DamageTestingRule damageRule, BurnTestingRule burn)
    {
        const string carriers = "rain in a battle where a participant of either team carries a rain item (59, 189, 223, 235, 285, 292, 419)";
        var how = weather switch
        {
            WeatherTestingRule.Bootstrap => $"{carriers}: world byte 6 = 2 in every bootstrap of it, no event 5",
            WeatherTestingRule.Event => $"{carriers}: event 5 = 2 in each seat's population answer after event 43, world byte 6 stays 0",
            WeatherTestingRule.EventTimed => $"{carriers}: event 5 = 2 in each seat's population answer after event 43, world byte 6 " +
                "stays 0; the rain ends once, event 5 = 0 to every populated seat at a moment seeded by the match id between 35 % and " +
                "65 % of the time limit, and a later population gets no event 5",
            WeatherTestingRule.RandomCycle => "each battle draws its season (configuration byte 15, 0..3) and its time of day (world byte " +
                "7: 5, the night, in half the battles, else 0..4) into every bootstrap of it, and its weather, clear 30 %, cloudy 20 %, " +
                $"rain 22.5 %, snow 22.5 %, fog 5 %, with {carriers}: world byte 6 stays 0 and event 5 in each seat's population answer after " +
                "event 43 gives a weather that is not clear; the rain ends once, event 5 = 0 to every populated seat at a moment seeded " +
                "by the match id between 35 % and 65 % of the time limit, and a later population gets no event 5; cloudy, snow and fog " +
                "last the battle; under aiSeed seeded the draws are seeded by the match id",
            _ => "world byte 6 is 0 and no event 5: every battle is clear",
        };
        var hits = damage == WeatherDamageTestingRule.Multiplier
            ? "in rain and snow the fire share is 0 and a burn takes 1 Life a quarter second, Wind and Lightning x 1.25, in snow Ice " +
              "x 1.5" + (elementDamage == ElementDamageTestingRule.Off || damageRule != DamageTestingRule.Formula
                  ? "; the element share needs elementDamage table and damage formula, which are not both on" : "") +
              (burn == BurnTestingRule.Off ? "; burn off: no burn to slow" : "") +
              (weather == WeatherTestingRule.Off ? "; weather off: every battle is clear, so nothing changes" : "")
            : "the weather changes no damage";
        return $"Weather: {weather} ({how}); weather damage: {damage} ({hits}).";
    }

    /// <summary>The weather of the match from the frozen loadouts (called by the constructor; its line is the match's first).</summary>
    private void DecideWeather()
    {
        var carrier = Participants.FirstOrDefault(participant => BattleWeather.RainItem(SpecialItemOf(participant)));
        if (_weatherRule == WeatherTestingRule.RandomCycle)
        {
            (_cycleSeason, _cycleTime, _weather) = CycleDraw(CycleRandom(), carrier is not null);
            _weatherEnd = _weather == BattleWeather.Rain ? BattleWeather.RainEnd(Id, Rules.TimeLimitSeconds) : TimeSpan.MaxValue;
            ConsoleLog.Info($"Arena match {Id}: weather {BattleWeather.Name(_weather)} (testing.weather RandomCycle, " +
                (carrier is null ? "drawn" : $"p{carrier.Index} special item {SpecialItemOf(carrier)}") +
                $"; season {_cycleSeason} in configuration byte 15 and time of day {_cycleTime} in world byte 7 of every bootstrap, " +
                "world byte 6 stays 0; " + (_weather == BattleWeather.Clear ? "no event 5"
                    : "event 5 in each population answer" + (_weather == BattleWeather.Rain
                        ? $", clear after {(int)_weatherEnd.TotalSeconds} s of {Rules.TimeLimitSeconds}" : ", for the whole battle")) + ").");
            return;
        }
        if (carrier is null)
        {
            ConsoleLog.Info($"Arena match {Id}: weather clear (testing.weather {_weatherRule}: no participant carries a rain item).");
            return;
        }
        _weather = BattleWeather.Rain;
        if (WeatherTimed)
            _weatherEnd = BattleWeather.RainEnd(Id, Rules.TimeLimitSeconds);
        ConsoleLog.Info($"Arena match {Id}: weather rain (p{carrier.Index} special item {SpecialItemOf(carrier)}; testing.weather " +
            $"{_weatherRule}: " + (_weatherRule == WeatherTestingRule.Bootstrap ? "world byte 6 = 2 in every bootstrap"
                : "event 5 in each population answer" + (WeatherTimed
                    ? $", clear after {(int)_weatherEnd.TotalSeconds} s of {Rules.TimeLimitSeconds}" : "")) + ").");
    }

    /// <summary>
    /// This match stamps its bootstraps: its weather in world byte 6 under bootstrap, its season and time of day (configuration byte 15,
    /// world byte 7) under randomCycle.
    /// </summary>
    internal bool WeatherStamped { get { lock (_gate) return _weatherRule == WeatherTestingRule.RandomCycle ||
        (_weatherRule == WeatherTestingRule.Bootstrap && _weather != BattleWeather.Clear); } }

    internal byte[] StampWeather(byte[] packet)
    {
        var world = packet.Length - TutorialBattleBootstrapCodec.WorldLength;
        if (world < 2 || packet[world - 2] != TutorialBattleBootstrapCodec.WorldLength >> 8 ||
            packet[world - 1] != (TutorialBattleBootstrapCodec.WorldLength & 0xFF))
            throw new InvalidDataException("The Arena bootstrap does not end with its world section.");
        lock (_gate)
        {
            if (_weatherRule == WeatherTestingRule.RandomCycle)
            {
                // World byte 6 stays 0: event 5 after the scene's init gives the weather with the cross-fade.
                var config = world - 2 - TutorialBattleBootstrapCodec.ConfigurationLength;
                if (config < 2 || packet[config - 2] != TutorialBattleBootstrapCodec.ConfigurationLength >> 8 ||
                    packet[config - 1] != (TutorialBattleBootstrapCodec.ConfigurationLength & 0xFF))
                    throw new InvalidDataException("The Arena bootstrap has no expected configuration section.");
                packet[config + 15] = _cycleSeason;
                packet[world + 7] = _cycleTime;
            }
            else
                packet[world + BattleWeather.WorldByte] = _weather;
        }
        return packet;
    }

    /// <summary>Event 5 of the weather now at the end of a seat's population answer (after event 43), when it is not clear.</summary>
    private void PopulateWeather(int participant, int sequence, List<byte[]> packets)
    {
        if (_weather == BattleWeather.Clear)
            return;
        packets.Add(ArenaBattleCodec.Weather(new ArenaBattleCodec.Events(), _weather).Build(sequence));
        _weatherPopulations++;
        if (_weatherLines++ < WeatherTraceLines)
            AuthorityLine($"p{participant}: event 5 {BattleWeather.Name(_weather)} in its population answer.");
    }

    /// <summary>The timed rain's end: once, event 5 = 0 to every populated seat; the population answers carry nothing after it.</summary>
    private void WeatherTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_weather == BattleWeather.Clear || _weatherEnded || _startedAt is not { } started || now - started < _weatherEnd)
            return;
        var was = _weather;
        _weatherEnded = true;
        _weather = BattleWeather.Clear;
        foreach (var seat in PopulatedSeats(-1))
        {
            Queue(outbound, seat.Participant, ArenaBattleCodec.Weather(new ArenaBattleCodec.Events(), BattleWeather.Clear));
            _weatherEndSeats++;
        }
        AuthorityLine($"weather {BattleWeather.Name(was)} -> clear after {(int)(now - started).TotalSeconds} s of {Rules.TimeLimitSeconds} " +
            $"(event 5 to {_weatherEndSeats} seat(s)).");
    }

    /// <summary>The element's share in this match's weather, and its note for the damage trace.</summary>
    private (int Permille, string Note) WeatherShare(int element, int level, int resisted, int permille, bool traced)
    {
        var factor = BattleWeather.SharePermille(element, _weather);
        var scaled = permille * factor / 1000;
        if (!traced)
            return (scaled, "");
        var note = $", element {element} level {level}{(resisted > 0 ? $" (gear -{resisted})" : "")} {BattleWeather.Name(_weather)} x {factor}/1000";
        return (scaled, scaled > 0 ? $"{note} x {1000 + scaled}/1000" : note);
    }

    /// <summary>A player's Life in the client's own units: <paramref name="each"/> a quarter, never below 1.</summary>
    private int BurnPlayerBy(int participant, long quarters, int each)
    {
        var life = (int)Math.Max(1, _health[participant] - each * quarters);
        var taken = _health[participant] - life;
        _health[participant] = (ushort)life;
        return taken;
    }

    /// <summary>
    /// An NPC loses what makes the Life it is shown (event 37) <paramref name="each"/> a quarter lower, never below 1: the least server
    /// Life whose shown Life is that; returns the shown Life it lost.
    /// </summary>
    private int BurnNpcBy(ushort role, ushort health, long quarters, int each)
    {
        var shown = ShownLife(role, health);
        var target = (int)Math.Max(1, shown - each * quarters);
        int low = 1, high = health;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ShownLife(role, (ushort)middle) >= target)
                high = middle;
            else
                low = middle + 1;
        }
        if (!_npcs.TryBurn(role, (ushort)low))
            return 0;
        return shown - ShownLife(role, (ushort)low);
    }
}
