using Legacy.Server.Protocol;

namespace Legacy.Server.Game.Scenario;

/// <summary>One 12-byte quest row of the lists 191 / 294, 44 and 110F.</summary>
public readonly record struct QuestRow(ushort Quest, byte Status, byte History, ushort Client)
{
    public const byte Executed = 1, Report = 2, Available = 3;
}

/// <summary>The quest engine's packets under retail (big-endian, the sequence of the request, never 0).</summary>
public static class QuestWireCodec
{
    public const ushort OfferTask = CityNpcMenus.Quest;
    public const ushort ListTask = CityNpcMenus.QuestList;
    public const ushort ConfirmTask = 44; // Info ▸ Quests, "Confirm Quest", 0x2C
    public const ushort HistoryOpcode = 0x1129;
    public const ushort ExecuteOpcode = CityNpcMenus.ExecuteQuestRequest;

    public const int ConditionsChanged = unchecked((int)0xFFFF0D5F);

    /// <summary>The most rows a list carries: 191 / 294 at most 0x35, 44 and 110F at most 5.</summary>
    public const int MaximumListRows = QuestRules.MaximumListRows, MaximumShortRows = 5;

    /// <summary>The most records of 1129: the client's frame holds 1000 (0x6724); the catalog has 325 quests.</summary>
    public const int MaximumHistory = 325;

    public const int OfferLength = 21, RowLength = 12, HistoryRecordLength = 24;

    public static byte[] BuildOffer(int sequence, ushort quest, byte held, byte history, ushort client, bool full)
    {
        Sequence(sequence);
        if (!QuestCatalog.IsSendable(quest))
            throw new ArgumentOutOfRangeException(nameof(quest), "A quest of 0A0B 180 is 1..1000 with a header.");
        if (held > QuestRules.MaximumActive || full && held < QuestRules.MaximumActive)
            throw new ArgumentOutOfRangeException(nameof(held), "B is the quests held (0..5); F is −1 only with B = 5.");
        Check(history);
        var writer = Begin(sequence, OfferTask);
        writer.WriteUInt16(quest);
        writer.WriteByte(held);
        writer.WriteUInt16(0);
        writer.WriteByte(history);
        writer.WriteUInt16(client);
        writer.WriteByte(full ? (byte)0xFF : (byte)0);
        return writer.ToArray();
    }

    public static byte[] BuildList(int sequence, ushort task, byte held, IReadOnlyList<QuestRow> rows)
    {
        Sequence(sequence);
        ArgumentNullException.ThrowIfNull(rows);
        var most = task switch
        {
            ListTask => MaximumListRows,
            ConfirmTask => MaximumShortRows,
            _ => throw new ArgumentOutOfRangeException(nameof(task)),
        };
        if (rows.Count == 0 || rows.Count > most)
            throw new ArgumentOutOfRangeException(nameof(rows), $"A list of task {task} carries 1..{most} rows (0 removes the menu row).");
        var writer = Begin(sequence, task);
        Rows(writer, held, rows);
        return writer.ToArray();
    }

    /// <summary>S2C 110F with 1..5 rows; no row is the Clerk's empty list (<see cref="CityClerk.BuildEmptyQuestList"/>).</summary>
    public static byte[] BuildExecute(int sequence, byte held, IReadOnlyList<QuestRow> rows)
    {
        Sequence(sequence);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            return CityClerk.BuildEmptyQuestList(sequence);
        if (rows.Count > MaximumShortRows)
            throw new ArgumentOutOfRangeException(nameof(rows), "110F carries at most 5 rows.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ExecuteOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        Rows(writer, held, rows);
        return writer.ToArray();
    }

    /// <summary>S2C 1129: the records of the quests handed in, in the order given, with their history bits.</summary>
    public static byte[] BuildHistory(int sequence, IReadOnlyList<(ushort Quest, byte Flags)> records)
    {
        Sequence(sequence);
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count > MaximumHistory)
            throw new ArgumentOutOfRangeException(nameof(records), $"1129 carries at most {MaximumHistory} records.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(HistoryOpcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteUInt16((ushort)records.Count);
        foreach (var (quest, _) in records)
        {
            if (!QuestCatalog.IsSendable(quest))
                throw new ArgumentOutOfRangeException(nameof(records), "A quest of 1129 is 1..1000 with a header.");
            writer.WriteUInt16(quest);
            writer.WriteBytes(new byte[HistoryRecordLength - 2]);
        }
        foreach (var bit in new byte[] { 1, 2, 4 })
            writer.WriteBytes(Bits(records, bit));
        return writer.ToArray();
    }

    /// <summary>Record i is bit i % 8 of byte i / 8, least significant first.</summary>
    public static byte[] Bits(IReadOnlyList<(ushort Quest, byte Flags)> records, byte flag)
    {
        var bits = new byte[(records.Count + 7) / 8];
        for (var i = 0; i < records.Count; i++)
            if ((records[i].Flags & flag) != 0)
                bits[i / 8] |= (byte)(1 << (i % 8));
        return bits;
    }

    /// <summary>
    /// S2C 0A03 of the list 191: the result (1: go on with the script that follows; <see cref="ConditionsChanged"/>) and the task.
    /// </summary>
    public static byte[] BuildListAction(int sequence, int result)
    {
        Sequence(sequence);
        if (result == 0)
            throw new ArgumentOutOfRangeException(nameof(result), "0A03 result 0 leaves the list waiting.");
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(ListTask);
        return writer.ToArray();
    }

    /// <summary>S2C 0A0B {seq, −1, task}: the task retired without a message.</summary>
    public static byte[] BuildSilent(int sequence, ushort task)
    {
        Sequence(sequence);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(-1);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }

    private static void Rows(NetworkPacketWriter writer, byte held, IReadOnlyList<QuestRow> rows)
    {
        if (held > QuestRules.MaximumActive)
            throw new ArgumentOutOfRangeException(nameof(held), "h1 is the quests held, 0..5.");
        writer.WriteByte(0);
        writer.WriteByte(held);
        writer.WriteByte((byte)rows.Count);
        foreach (var row in rows)
        {
            if (!QuestCatalog.IsSendable(row.Quest))
                throw new ArgumentOutOfRangeException(nameof(rows), "A quest row's quest is 1..1000 with a header.");
            if (row.Status is not (QuestRow.Executed or QuestRow.Report or QuestRow.Available))
                throw new ArgumentOutOfRangeException(nameof(rows), "A quest row's status is 1, 2 or 3.");
            Check(row.History);
            writer.WriteUInt16(row.Quest);
            writer.WriteUInt16(0);
            writer.WriteUInt16(0);
            writer.WriteByte(row.Status);
            writer.WriteByte(row.History);
            writer.WriteUInt16(row.Client);
            writer.WriteByte(0xFF);
            writer.WriteByte(0);
        }
    }

    private static void Check(byte history)
    {
        if (history is not (0 or 1 or 3 or 5 or 7))
            throw new ArgumentOutOfRangeException(nameof(history), "D is 0 or Experience with its other bits (1, 3, 5, 7).");
    }

    private static void Sequence(int sequence)
    {
        if (sequence == 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "A reply's sequence is its request's, never 0 (every sink takes 0).");
    }

    private static NetworkPacketWriter Begin(int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        return writer;
    }
}
