using System.Buffers.Binary;

namespace Legacy.Server.Game.Scenario;

public static partial class QuestBoard
{
    /// <summary>At most this many selectors a session are remembered (the oldest forgotten first).</summary>
    internal const int StartedLimit = 16;

    private static void Remember(State state, int selector)
    {
        // testing.progression retail: the oldest selector is forgotten first, one at a time (RememberInOrder).
        if (Configuration.ProgressionRules.Retail)
        {
            RememberInOrder(state, selector);
            return;
        }
        if (state.Started.Count >= StartedLimit && !state.Started.Contains(selector))
            state.Started.Clear();
        state.Started.Add(selector);
    }

    /// <summary>The selectors of the city and the Courtyard share one set.</summary>
    private static void RememberInOrder(State state, int selector)
    {
        if (!state.Started.Add(selector))
            return;
        state.StartedOrder.Enqueue(selector);
        while (state.StartedOrder.Count > StartedLimit)
            state.Started.Remove(state.StartedOrder.Dequeue());
    }

    internal static bool StartedHere(GameSessionContext session, int selector)
    {
        if (!States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
            return state.Started.Contains(selector);
    }

    private static bool Late(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(packet[2..]);
        var value = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var selector = BinaryPrimitives.ReadInt32BigEndian(packet[10..]);
        // The outstanding one keeps the processor's own {seq, 1}; only a selector of this engine that is no longer outstanding is taken.
        if (selector <= 0 || session.OutstandingClientScript == selector || !StartedHere(session, selector))
            return false;
        result = GameProtocolResult.One(ScriptCompletions.Completed(sequence));
        Log(session, $"1114 (seq {sequence}) of {selector} value {value}: the script is no longer outstanding; answered {{seq, 1}}, nothing recorded.");
        return true;
    }
}
