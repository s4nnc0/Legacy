namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>Event 58 kind 5: the slow.</summary>
    public const uint SlowEffect = 5;

    /// <summary>The largest ticks event 58 carries.</summary>
    public const uint TimedEffectMaximumTicks = 0xBB8;

    /// <summary>
    /// Event 58: a participant's timed effect, the absolute participant 5 bits (at most 0x18), the kind 3 bits (at most 5) and the ticks 12
    /// bits (at most 0xBB8).
    /// </summary>
    public static Events TimedEffect(Events events, int participant, uint kind, uint ticks) =>
        participant is >= 0 and <= 0x18 && kind <= SlowEffect && ticks <= TimedEffectMaximumTicks
            ? events.Add((58, 7), ((uint)participant, 5), (kind, 3), (ticks, 12))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 58 takes participant 0..24, kind 0..5, ticks 0..3000 " +
                $"(participant {participant}, kind {kind}, ticks {ticks})");
}
