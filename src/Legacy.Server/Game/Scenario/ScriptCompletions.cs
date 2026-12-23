using System.Buffers.Binary;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

public static class ScriptCompletions
{
    /// <summary>A row: true when the outstanding <paramref name="selector"/> is its script and its value was taken.</summary>
    public delegate bool Row(GameSessionContext session, IGameRepository repository, uint sequence, int value, int selector);

    private static readonly object Gate = new();
    private static (string Name, Row Row)[] s_rows = [(QuestBoard.ScriptRows, QuestBoard.Completion)];

    /// <summary>The rows in the order they are asked.</summary>
    public static IReadOnlyList<string> Names => [.. s_rows.Select(row => row.Name)];

    /// <summary>Adds a row once by its name.</summary>
    public static void Register(string name, Row row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(row);
        lock (Gate)
            if (s_rows.All(item => item.Name != name))
                s_rows = [.. s_rows, (name, row)];
    }

    public static bool TryDispatch(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 14 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.ClientScriptCompletion)
            return false;
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(packet[2..]);
        var value = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var selector = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
        if (selector <= 0 || session.OutstandingClientScript != selector)
            return false;
        foreach (var (_, row) in s_rows)
        {
            if (!row(session, repository, sequence, value, selector))
                continue;
            session.OutstandingClientScript = null;
            result = GameProtocolResult.One(Completed(sequence));
            return true;
        }
        return false;
    }

    /// <summary>A row whose script leaves the conversation held: null when <paramref name="selector"/> is not its script.</summary>
    public delegate IReadOnlyList<byte[]>? HeldRow(GameSessionContext session, IGameRepository repository, World.WorldSnapshot world,
        uint sequence, int value, int selector);

    // Empty until the first dispatch registers the quest rooms' row (no type initializer and no method group reach a packet writer).
    private static (string Name, HeldRow Row)[] s_held = [];

    /// <summary>Adds a row of held scripts once by its name.</summary>
    public static void RegisterHeld(string name, HeldRow row)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(row);
        lock (Gate)
            if (s_held.All(item => item.Name != name))
                s_held = [.. s_held, (name, row)];
    }

    public static bool TryDispatch(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, World.WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 14 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.ClientScriptCompletion)
            return false;
        // testing.progression retail: the held rows registered explicitly, the direct way's first, then the Courtyard quests'
        // (CourtyardQuestRoom.cs).
        if (Configuration.ProgressionRules.Retail) CourtyardQuestRoom.RegisterRows(); else
        if (s_held.Length == 0)
            RegisterHeld(QuestRoomSession.ScriptRows, (who, store, scenes, number, given, script) => QuestRoomSession.Completion(who, store, scenes, number, given, script));
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(packet[2..]);
        var value = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var selector = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
        if (selector > 0 && session.OutstandingClientScript == selector)
            foreach (var (_, row) in s_held)
            {
                if (row(session, repository, world, sequence, value, selector) is not { } follow)
                    continue;
                // A row that starts a script of its own (in what follows) keeps it outstanding.
                if (session.OutstandingClientScript == selector)
                    session.OutstandingClientScript = null;
                result = GameProtocolResult.Aggregate([Completed(sequence), .. follow]);
                return true;
            }
        return TryDispatch(session, packet, repository, out result);
    }

    /// <summary>S2C 1114 {seq, 1}.</summary>
    public static byte[] Completed(uint sequence)
    {
        var reply = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(reply, (ushort)GameOpcode.ClientScriptCompletion);
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(2), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(6), 1);
        return reply;
    }
}
