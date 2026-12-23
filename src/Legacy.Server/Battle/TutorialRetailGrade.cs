using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>How the First Battle (task 573) ends under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
internal enum TutorialRetailEnding : byte
{
    /// <summary>The enemy unit captain (object 297, texts 79 / 85 / 98 of 4001 table 1179) fell before 8:00: Grade S.</summary>
    CaptainDefeated = 1,

    WavesCleared = 2,

    /// <summary>The 8:00 clock ran out, in any phase: Grade A.</summary>
    TimeUp = 3,
}

internal readonly record struct TutorialRetailLine(bool Speech, ushort Text, ushort Actor, ushort? Reference = null);

/// <summary>The First Battle's grade under <see cref="Configuration.ProgressionTestingRule.Retail"/>, in one place.</summary>
internal static class TutorialRetailGrade
{
    /// <summary>
    /// The player's K.O.s at the fall of the last soldier wave from which the captain comes, with <see cref="CaptainTimeLeft"/>.
    /// </summary>
    internal const ushort CaptainKnockouts = 190;

    /// <summary>
    /// The time left of the 8:00 at the fall of the last body of the last soldier wave from which the captain comes: 60.000 s.
    /// </summary>
    internal static readonly TimeSpan CaptainTimeLeft = TimeSpan.FromSeconds(60);

    /// <summary>Grade S, row 0x663.</summary>
    internal const byte S = 7;

    /// <summary>Grade A, row 0x664.</summary>
    internal const byte A = 6;

    /// <summary>64:02 selector 1: team 0 wins.</summary>
    internal const byte Selector = 1;

    /// <summary>Authored object 2 of CAPF entry 740, the ruler (texts 49 and 50 are the ruler's own lines, by ruler variant).</summary>
    internal const ushort RulerActor = 2;

    /// <summary>Authored object 11 of CAPF entry 740, the Instructor (text 46).</summary>
    internal const ushort InstructorActor = 11;

    private const byte EventQuestCommand = 22;
    private const ushort EvaluationCommand = 33;

    /// <summary>Event 22 command 72: a text of the task's own table about an authored actor, shown as a notification.</summary>
    private const ushort ReferencedNotificationCommand = 72;

    /// <summary>
    /// Argument 3 of command 72: not 0, so the client writes the line without its test of the actor's group, as command 74 names an actor
    /// without one.
    /// </summary>
    private const ushort WithoutGroupTest = 1;

    /// <summary>Authored actors above 0x2FF have no slot.</summary>
    private const int AuthoredActorLimit = 0x300;

    /// <summary>How long the client keeps one event-22 text before it takes the next, as the server models it: 5.5 s.</summary>
    internal static readonly TimeSpan ClientTextTime = TimeSpan.FromMilliseconds(5500);

    /// <summary>
    /// The pause from the client's take of the last closing line to the grade: 5 s, with 64:02 500 ms later the line is shown in full (5331
    /// ms) before 64:02 empties the client's text queue and hides the text.
    /// </summary>
    internal static readonly TimeSpan ClosingHold = TimeSpan.FromSeconds(5);

    private static readonly TutorialRetailLine[] CaptainLines =
    [
        new(false, 98, 0),
        new(false, 97, 0, RulerActor),
        new(true, 49, RulerActor),
        new(true, 50, RulerActor),
    ];

    private static readonly TutorialRetailLine[] ClearedLines =
    [
        new(true, 46, InstructorActor),
        new(false, 97, 0, RulerActor),
        new(true, 49, RulerActor),
        new(true, 50, RulerActor),
    ];

    private static readonly TutorialRetailLine[] TimeUpLines =
    [
        new(true, 46, InstructorActor),
        new(false, 51, 0), // "Quest complete!"
    ];

    /// <summary>The K.O. part of the captain's rule (<see cref="CaptainComes"/>).</summary>
    internal static bool CaptainWave(ushort playerKnockouts) => playerKnockouts >= CaptainKnockouts;

    /// <summary>Whether the captain comes after the last soldier wave.</summary>
    internal static bool CaptainComes(ushort playerKnockouts, TimeSpan left) => CaptainWave(playerKnockouts) && left >= CaptainTimeLeft;

    /// <summary>The grade of <paramref name="ending"/>.</summary>
    internal static byte EvaluationOf(TutorialRetailEnding ending) => ending switch
    {
        TutorialRetailEnding.CaptainDefeated => S,
        TutorialRetailEnding.WavesCleared => A,
        TutorialRetailEnding.TimeUp => A,
        _ => throw new ArgumentOutOfRangeException(nameof(ending)),
    };

    /// <summary>
    /// The lines after the end, in their order: S #98, #97, #49, #50; A after the waves #46, #97, #49, #50; A by time #46, #51 (no #45
    /// "Time's up!", no return of the ruler).
    /// </summary>
    internal static IReadOnlyList<TutorialRetailLine> ClosingLines(TutorialRetailEnding ending) => ending switch
    {
        TutorialRetailEnding.CaptainDefeated => CaptainLines,
        TutorialRetailEnding.WavesCleared => ClearedLines,
        TutorialRetailEnding.TimeUp => TimeUpLines,
        _ => throw new ArgumentOutOfRangeException(nameof(ending)),
    };

    /// <summary>Whether the client shows <paramref name="evaluation"/> as itself: 0 (with selector 2) or a letter 2..7.</summary>
    internal static bool IsSendable(int evaluation) => evaluation is 0 or (>= 2 and <= 7);

    internal static bool IsClientText(byte[] packet)
    {
        if (packet.Length != 27 || packet[0] != 0x65 || (packet[7] & 0x7F) != EventQuestCommand)
            return false;
        var command = (packet[7] >> 7) | (packet[8] << 1) | ((packet[9] & 0x7F) << 9);
        return command is 0 or 2 or ReferencedNotificationCommand or 74;
    }

    /// <summary>The grade packet, 27 bytes.</summary>
    internal static byte[] BuildEvaluation(int sequence, byte evaluation)
    {
        if (!IsSendable(evaluation))
            throw new ArgumentOutOfRangeException(nameof(evaluation), "The grade is 0 or one of the letters 2..7.");
        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        Write(packet.AsSpan(7), ref cursor, EventQuestCommand, 7);
        Write(packet.AsSpan(7), ref cursor, EvaluationCommand, 16);
        Write(packet.AsSpan(7), ref cursor, evaluation, 16);
        // Seven zero arguments and the zero terminator: the remaining 119 bits stay 0.
        return packet;
    }

    /// <summary>A notification about an authored actor (<see cref="ReferencedNotificationCommand"/>), 27 bytes.</summary>
    internal static byte[] BuildReferencedNotification(int sequence, ushort text, ushort referencedActor)
    {
        if (text >= TutorialMissionPresentationCodec.LocalTextCount)
            throw new ArgumentOutOfRangeException(nameof(text), "Table 1179 holds 113 texts.");
        if (referencedActor >= AuthoredActorLimit)
            throw new ArgumentOutOfRangeException(nameof(referencedActor), "Authored actors above 0x2FF have no slot.");
        var notification = new byte[27];
        notification[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(notification.AsSpan(1), sequence);
        var payload = notification.AsSpan(7);
        var at = 0;
        Write(payload, ref at, EventQuestCommand, 7);
        Write(payload, ref at, ReferencedNotificationCommand, 16);
        Write(payload, ref at, text, 16);
        Write(payload, ref at, (uint)(referencedActor >> 8), 16);
        Write(payload, ref at, (uint)(referencedActor & 0xFF), 16);
        Write(payload, ref at, WithoutGroupTest, 16);
        // Four zero arguments and the zero terminator: the remaining 71 bits stay 0.
        return notification;
    }

    private static void Write(Span<byte> bytes, ref int cursor, uint value, int count)
    {
        for (var bit = 0; bit < count; bit++, cursor++)
            if (((value >> bit) & 1) != 0)
                bytes[cursor >> 3] |= (byte)(1 << (cursor & 7));
    }
}
