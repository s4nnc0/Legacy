using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Talk in a battle, which never goes through the town chat (0501/0504).</summary>
public sealed partial class ArenaMatch
{
    public const int ShoutEvent = 20;
    public const int ChatEvent = 21;
    public const int ShoutCount = 0x25;
    public const int ChatBytes = 0x138;
    public const int ChatBodyBits = 4 + 5 + ChatBytes * 8;
    public const byte NoChatTarget = 0x19;

    private int _talkTrace;

    /// <summary>The shouts and chat lines of one report, to the seats they reach.</summary>
    private void RelayTalk(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (Find(participant) is not { } speaker)
            return;
        foreach (var item in events)
        {
            if (item.Id == ShoutEvent)
            {
                var shout = ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 6);
                if (shout >= ShoutCount)
                    continue;
                var seats = PopulatedSeats(-1).ToList();
                foreach (var seat in seats)
                    Queue(outbound, seat.Participant, ArenaBattleCodec.Shout(new ArenaBattleCodec.Events(), (byte)shout, (byte)participant));
                if (_talkTrace++ < 60)
                    ConsoleLog.Info($"Arena match {Id}: p{participant} shouted {shout} (event 49 to {seats.Count} seat(s)).");
            }
            else if (item.Id == ChatEvent && item.BodyLength == ChatBodyBits)
            {
                var channel = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 4);
                var target = (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 4, 5);
                if (channel is 4 or 8 or 9 or > 12)
                    continue;
                var text = new byte[ChatBytes];
                for (var index = 0; index < ChatBytes; index++)
                    text[index] = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 9 + index * 8, 8);
                if (TryHandleArenaEmblem(participant, channel, text, outbound))
                    continue;
                var listeners = PopulatedSeats(participant).Where(seat => Find(seat.Participant) is { } listener && channel switch
                {
                    1 => seat.Participant == target,
                    2 or 12 => true,
                    _ => listener.Team == speaker.Team,
                }).ToList();
                foreach (var seat in listeners)
                    Queue(outbound, seat.Participant, ArenaBattleCodec.Chat(new ArenaBattleCodec.Events(), channel, (byte)participant, text));
                if (_talkTrace++ < 60)
                    ConsoleLog.Info($"Arena match {Id}: p{participant} chat on channel {channel}" +
                        $"{(channel == 1 ? $" to p{target}" : "")} (event 50 to {listeners.Count} seat(s)).");
            }
        }
    }
}
