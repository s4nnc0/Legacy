namespace Legacy.Server.Battle;

/// <summary>S2C 57, 59, 60 and 61, the server's side of the lieutenants' skills.</summary>
public static partial class ArenaBattleCodec
{
    /// <summary>The highest armor event 57 carries.</summary>
    public const uint ArmorMaximum = 10;

    /// <summary>The highest step value of events 59 and 61; the client stores the value less <see cref="NoStep"/>.</summary>
    public const uint StepMaximum = 8;

    /// <summary>The step value that is no step.</summary>
    public const uint NoStep = 4;

    /// <summary>The highest participant index the client's records hold (0..0x18).</summary>
    public const int LastClientParticipant = 0x18;

    /// <summary>Event 57: the object 10 bits (at most 0x2FF) and its armor 4 bits (at most 10).</summary>
    public static Events ArmorLevel(Events events, int objectId, uint armor) =>
        objectId is >= 0 and <= S2CLayout.LastObject && armor <= ArmorMaximum
            ? events.Add((57, 7), ((uint)objectId, 10), (armor, 4))
            : throw new ArgumentOutOfRangeException(nameof(objectId), $"event 57 takes object 0..767 and armor 0..10 (object {objectId}, armor {armor})");

    public static Events SearchRange(Events events, int participant, uint value) =>
        participant is >= 0 and <= LastClientParticipant && value <= StepMaximum
            ? events.Add((59, 7), ((uint)participant, 5), (value, 4))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 59 takes participant 0..24 and value 0..8 (participant {participant}, value {value})");

    /// <summary>Event 60: the participant 5 bits.</summary>
    public static Events EmptyRing(Events events, int participant) =>
        participant is >= 0 and <= LastClientParticipant
            ? events.Add((60, 7), ((uint)participant, 5))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 60 takes participant 0..24 (participant {participant})");

    public static Events ElementDefense(Events events, int participant, uint value) =>
        participant is >= 0 and <= LastClientParticipant && value <= StepMaximum
            ? events.Add((61, 7), ((uint)participant, 5), (value, 4))
            : throw new ArgumentOutOfRangeException(nameof(participant), $"event 61 takes participant 0..24 and value 0..8 (participant {participant}, value {value})");
}
