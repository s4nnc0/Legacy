namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>The largest participant event 87 carries.</summary>
    public const int SelectorParticipantMaximum = 0x18;

    /// <summary>The largest value event 87 carries.</summary>
    public const byte SelectorValueMaximum = 0x1A;

    public static Events AdvanceSelector(Events events, int participant, byte value) =>
        participant is >= 0 and <= SelectorParticipantMaximum && value <= SelectorValueMaximum
            ? events.Add((87, 7), ((uint)participant, 5), (value, 5))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 87 takes participant 0..24 and value 0..26 " +
                $"(participant {participant}, value {value})");
}
