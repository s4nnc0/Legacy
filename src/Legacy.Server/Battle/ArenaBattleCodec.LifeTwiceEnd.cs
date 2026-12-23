namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    public const uint LifeTwiceEndEvent = 23;

    /// <summary>The highest participant index event 23 carries.</summary>
    public const int LifeTwiceEndLastParticipant = 0x18;

    /// <summary>The highest Life event 23 carries.</summary>
    public const ushort LifeTwiceEndMaximumLife = 0x640;

    /// <summary>Event 23: the absolute participant 5 bits and the Life 11 bits.</summary>
    public static Events LifeTwiceEnd(Events events, int participant, ushort life) =>
        participant is >= 0 and <= LifeTwiceEndLastParticipant && life <= LifeTwiceEndMaximumLife
            ? events.Add((LifeTwiceEndEvent, 7), ((uint)participant, 5), (life, 11))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 23 takes participant 0..24 and Life 0..1600 " +
                $"(participant {participant}, Life {life})");
}
