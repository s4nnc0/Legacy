using System.Text;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Arena-only voluntary exit.</summary>
public sealed partial class ArenaMatch
{
    private const bool ArenaExitEnabled = true;
    public const string ArenaExitCommand = "!endarena";
    private bool _arenaExitWithoutReceipt;

    private bool ArenaExitOn => ArenaExitEnabled && Rules.Mode == ArenaBattleCodec.ArenaMode;

    /// <summary>Under the match lock.</summary>
    private bool TryCloseEmptyArena()
    {
        if (!ArenaExitOn || Outcome is not null || (EndSettleOn && _creditFrozen) ||
            Participants.Any(player => !_gone[player.Index]))
            return false;
        Outcome = ArenaOutcomeCode.Draw;
        ConsoleLog.Info($"Arena match {Id}: last human left; stopped without result (Arena exit cleanup).");
        return true;
    }

    private int ArenaEndHonor(ArenaOutcomeCode code, ArenaParticipant participant) =>
        _arenaExitWithoutReceipt ? 0 : HonorWithSupport(code, participant);

    /// <summary>Recognize only a complete Say-chat message, not a shout, tell, or piece of ordinary text.</summary>
    private static bool IsArenaExitMessage(ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item)
    {
        if (item.Id != ChatEvent || item.BodyLength != ChatBodyBits ||
            ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 4) != 0)
            return false;
        Span<byte> text = stackalloc byte[ChatBytes];
        for (var i = 0; i < text.Length; i++)
            text[i] = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 9 + i * 8, 8);
        var end = text.IndexOf((byte)0);
        var message = Encoding.UTF8.GetString(end < 0 ? text : text[..end]);
        return message.Trim().Equals(ArenaExitCommand, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Under the report lock after the requesting seat is authenticated, connected and populated.</summary>
    private bool TryHandleArenaExit(int participant, ReadOnlySpan<byte> payload,
        IReadOnlyList<ArenaBattleCodec.ClientEvent> events, Dictionary<long, List<byte[]>> outbound)
    {
        if (!ArenaExitOn || Outcome is not null || _gone[participant] ||
            _seats[participant] is not { Connected: true, Populated: true } seat)
            return false;

        foreach (var item in events)
        {
            if (!IsArenaExitMessage(payload, item))
                continue;

            // A natural outcome already settling should finish normally (usually within seconds).
            if (EndSettleOn && _creditFrozen)
                return true;

            if (Participants.Any(player => player.Index != participant && !_gone[player.Index]))
            {
                // Other humans may still be playing or loading.
                if (!ArenaBattleChannel.RequestArenaExit(seat.Session.ConnectionId))
                    ConsoleLog.Info($"Arena match {Id}: p{participant} exit already pending or no close-capable outlet.");
                return true;
            }

            // Last human: keep the native Results/House return path, but don't persist a match receipt, Honor, kills, weapon wear or any
            // artificial win/loss.
            _arenaExitWithoutReceipt = true;
            Finish(ArenaOutcomeCode.Draw, outbound, "voluntary Arena exit (!endarena), no receipt");
            return true;
        }
        return false;
    }
}
