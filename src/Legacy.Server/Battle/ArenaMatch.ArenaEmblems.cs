using System.Text;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Solo Arena practice, no persistent weapon changes.</summary>
public sealed partial class ArenaMatch
{
    private const string ArenaEmblemCommand = "!emblem";
    private const string ArenaEmblemUsage = "Usage: !emblem p/t. C1: t,c,p,m. C6: t,c,p,m,f,e.";

    internal static bool ArenaEmblemScope(byte mode, int participant, int humans) =>
        mode == ArenaBattleCodec.ArenaMode && participant == 0 && humans == 1;

    internal static bool TryParseArenaEmblems(string argument, out byte emblem1, out byte emblem6)
    {
        emblem1 = emblem6 = 0;
        var pair = argument.Split('/', StringSplitOptions.TrimEntries);
        if (pair.Length != 2)
            return false;
        var first = EmblemCode(pair[0]);
        var second = EmblemCode(pair[1]);
        if (first > WeaponEmblems.MaximumEmblem1 || second > WeaponEmblems.MaximumEmblem6)
            return false;
        emblem1 = first;
        emblem6 = second;
        return true;
    }

    private static byte EmblemCode(string name) => name.ToLowerInvariant() switch
    {
        "t" or "thrust" => 0,
        "c" or "crescent" => 1,
        "m" or "moon" => 2,
        "p" or "pierce" => 3,
        "f" or "fan" => 4,
        "e" or "eclipse" => 5,
        _ => byte.MaxValue,
    };

    /// <summary>Event 22: command (16 bits), eight 16-bit arguments.</summary>
    internal static ArenaBattleCodec.Events ArenaEmblemEvents(byte emblem1, byte emblem6)
    {
        if (emblem1 > WeaponEmblems.MaximumEmblem1 || emblem6 > WeaponEmblems.MaximumEmblem6)
            throw new ArgumentOutOfRangeException(nameof(emblem1));
        return new ArenaBattleCodec.Events()
            .Add((22, 7), (97, 16), (emblem1, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16))
            .Add((22, 7), (98, 16), (emblem6, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16));
    }

    private bool TryHandleArenaEmblem(int participant, byte channel, ReadOnlySpan<byte> text,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (Rules.Mode != ArenaBattleCodec.ArenaMode || channel != 0)
            return false;
        var end = text.IndexOf((byte)0);
        var message = Encoding.UTF8.GetString(end < 0 ? text : text[..end]).Trim();
        if (!message.StartsWith(ArenaEmblemCommand, StringComparison.OrdinalIgnoreCase) ||
            (message.Length > ArenaEmblemCommand.Length && !char.IsWhiteSpace(message[ArenaEmblemCommand.Length])))
            return false;

        // RelayTalk runs under the match report lock, after the seat's population and Outcome checks.
        if (Outcome is not null || _gone[participant] ||
            _seats[participant] is not { Connected: true, Populated: true } ||
            (EndSettleOn && _creditFrozen))
            return true;
        if (!ArenaEmblemScope(Rules.Mode, participant, Participants.Count))
        {
            ArenaEmblemFeedback(participant, "Emblem testing requires a solo Arena in the first team slot.", outbound);
            return true;
        }
        if (!TryParseArenaEmblems(message[ArenaEmblemCommand.Length..].Trim(), out var emblem1, out var emblem6))
        {
            ArenaEmblemFeedback(participant, ArenaEmblemUsage, outbound);
            return true;
        }
        if (_down[participant])
        {
            ArenaEmblemFeedback(participant, "Wait until you revive before changing emblems.", outbound);
            return true;
        }

        // Only the requesting seat receives the native setters.
        Queue(outbound, participant, ArenaEmblemEvents(emblem1, emblem6));
        var names = $"{WeaponEmblems.NameOf(emblem1)}/{WeaponEmblems.NameOf(emblem6)}";
        ArenaEmblemFeedback(participant, $"Arena emblems: {names} (this match only).", outbound);
        ConsoleLog.Info($"Arena match {Id}: p{participant} requested temporary emblems {names}.");
        return true;
    }

    // Client event 50 supports system channel 8.
    private void ArenaEmblemFeedback(int participant, string message, Dictionary<long, List<byte[]>> outbound)
    {
        var text = new byte[ChatBytes];
        Encoding.UTF8.GetBytes(message.AsSpan(), text.AsSpan());
        Queue(outbound, participant, ArenaBattleCodec.Chat(new ArenaBattleCodec.Events(), 8, (byte)participant, text));
    }
}
