using System.Buffers.Binary;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary><see cref="LoadingRowsTestingRule"/>: S2C 64:05, the state of one row of the loading screen.</summary>
public static class LoadingRows
{
    /// <summary>The state of a player who has loaded.</summary>
    public const int ReadyState = 4;

    /// <summary>The packet: the opcode and the three u32 the client reads.</summary>
    public const int PacketLength = 2 + 3 * 4;

    private static volatile LoadingRowsTestingRule _rule = LoadingRowsTestingRule.Off;

    /// <summary>The rule set at the start.</summary>
    public static LoadingRowsTestingRule Rule => _rule;

    public static bool On => _rule == LoadingRowsTestingRule.Ready;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(LoadingRowsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.loadingRows must be off or ready; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.loadingRows.</summary>
    public static string StartLine() => $"Loading rows: {_rule} (" + (On
        ? "64:05 state 4 for every player who has loaded, to the players of the match who still load; a player's own screen closes with its 64:07 unchanged)."
        : "no 64:05; the other players' rows on the loading screen stay on \"Connecting...\").");

    /// <summary>64:05: the row of <paramref name="participant"/> is "Ready".</summary>
    public static byte[] BuildReady(int participant)
    {
        if (participant is < 0 or >= ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(participant), participant, "A loading row is a seat of the match, 0..7.");
        var packet = new byte[PacketLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, (ushort)BattleOpcode.LoadingRow);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), ReadyState);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), participant);
        return packet;
    }

    /// <summary>The 02:04 answer of a Battle connection, not touched.</summary>
    internal static BattleProtocolResult AfterCommit(BattleProtocolResult answer, BattleSessionContext session, bool whole)
    {
        if (whole && answer.Packets.Count > 0 && session.Admission is { } admission && ArenaBattleRegistry.TryGet(admission, out var match, out var participant))
            match.ShowLoadingRow(participant, session);
        return answer;
    }

    /// <summary>
    /// The 02:06 answer of a seat with the rows of the players who have loaded after it; the answer itself is not touched.
    /// </summary>
    internal static BattleProtocolResult AfterBootstrap(BattleProtocolResult answer, ArenaMatch match, int participant, BattleSessionContext session)
    {
        var rows = match.LoadingRowsFor(participant, session);
        return rows.Count == 0 ? answer : answer with { Packets = [.. answer.Packets, .. rows] };
    }
}
