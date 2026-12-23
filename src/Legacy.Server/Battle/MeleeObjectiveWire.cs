namespace Legacy.Server.Battle;

/// <summary>The event-22 lines of a Melee objective (LoadData/4001 table 33, 0x20FFBE + row).</summary>
public static class MeleeObjectiveWire
{
    /// <summary>
    /// Table 33 rows of the Conditions line: #59 Suppress Enemy, #61 2,000 (the coloured line; no plain one exists), #65 Suppress All, #67
    /// 3,000.
    /// </summary>
    public static ushort ConditionsRow(byte objective) => objective switch
    {
        0 => 59,
        2 => 61,
        3 => 65,
        4 => 67,
        _ => ArenaBattleCodec.ConfrontConditions,
    };

    /// <summary>Table 33 rows of the opening chat-log line: #1 Suppress Enemy, #11 2,000, #64 Suppress All, #66 3,000.</summary>
    public static ushort OpeningRow(byte objective) => objective switch
    {
        0 => 1,
        2 => 11,
        3 => 64,
        4 => 66,
        _ => 0,
    };

    /// <summary>Event 22 command 73 with argument 3 = 1: the row about the object, written whether the object is alive or not.</summary>
    public static ArenaBattleCodec.Events OpeningLine(ArenaBattleCodec.Events events, ushort row, ushort objectId) =>
        objectId <= 0x2FF
            ? events.Add((22, 7), (ArenaBattleCodec.ChatMessageCommand, 16), (row, 16), ((uint)(objectId >> 8), 16), ((uint)(objectId & 0xFF), 16),
                (1, 16), (0, 16), (0, 16), (0, 16), (0, 16))
            : throw new ArgumentOutOfRangeException(nameof(objectId));
}
