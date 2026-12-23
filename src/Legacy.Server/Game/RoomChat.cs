using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary><see cref="RoomChatTestingRule"/>: the chat lines of Battle Preparations.</summary>
public static class RoomChat
{
    private static volatile RoomChatTestingRule _rule = RoomChatTestingRule.Off;

    /// <summary>The room requests of context 2: say and shout.</summary>
    public const ushort SayRequest = 0x056E, ShoutRequest = 0x0570;

    /// <summary>The room requests of context 2: trade line, force line, tell and reply.</summary>
    public const ushort TradeRequest = 0x0571, ForceRequest = 0x0573, TellRequest = 0x0574;

    /// <summary>Another player's say and shout in the room.</summary>
    public const ushort SayHeard = 0x6A6E, ShoutHeard = 0x6A70;

    /// <summary>Another player's trade line and force line in the room.</summary>
    public const ushort TradeHeard = 0x6A71, ForceHeard = 0x6A73;

    /// <summary>The longest tell the client's builders send: name, origin and text with their bytes at most 0x25D.</summary>
    public const int LongestTellRequest = 0x25D;

    /// <summary>The shortest tell: [op][seq], a name of one byte, NUL, u16 origin, NUL (an empty text, dropped).</summary>
    public const int ShortestTellRequest = 2 + 4 + 1 + 1 + 2 + 1;

    /// <summary>The longest name of a tell: ten characters of at most three UTF-8 bytes each.</summary>
    public const int LongestTellName = 30;

    /// <summary>The longest request the client's builders send: strlen + 7 at most 0x23D.</summary>
    public const int LongestRequest = 0x23D;

    /// <summary>The shortest request: [op][seq][00], an empty text.</summary>
    public const int ShortestRequest = 7;

    /// <summary>The longest line the parsers accept.</summary>
    public const int LongestLine = 2 + 4 + 2 + TownChat.NameBytes + 1 + 2 + TownChat.TextBytes + 1;

    /// <summary>The lines one connection may send in <see cref="WindowMilliseconds"/>; the rest are dropped.</summary>
    public const int LinesPerWindow = 4;

    /// <summary>The window of <see cref="LinesPerWindow"/>, in milliseconds.</summary>
    public const int WindowMilliseconds = 4000;

    /// <summary>The lines of requests absorbed without a line: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The clock of the line limit in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private static readonly ConditionalWeakTable<GameSessionContext, Allowance> Allowances = new();

    private static long _delivered;
    private static long _dropped;

    /// <summary>The lines delivered to at least one listener since the start.</summary>
    public static long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>The lines over the limit since the start.</summary>
    public static long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>The rule of every request afterwards (testing.roomChat, set once at start in both roles).</summary>
    public static RoomChatTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != RoomChatTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(RoomChatTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.roomChat must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.roomChat.</summary>
    public static string StartLine() => _rule == RoomChatTestingRule.Off
        ? "Room chat: Off (056E..0574 in Battle Preparations reach no handler and are swallowed)."
        : "Room chat: Retail (056E say, 0571 trade and 0573 force of a described member of an Arena, Melee or Mock room: " +
          "6A6E / 6A71 / 6A73 to every other described member of its own team; 0570 shout: 6A70 to every other described " +
          "member, both teams; entity 0, the bare name and its origin (0 or 1..59), the text cut at 0x21C, nothing back to the " +
          "speaker; 0574 tell and reply: the lookup of the town's 0506, 6A08 kind 0 to the named character, kind 1 or 2 back; " +
          $"at most {LinesPerWindow} lines per {WindowMilliseconds / 1000} s per connection; a launched room or a member not " +
          "described hears and says nothing; a request of no room swallowed unchanged; 0572 left to the usual handlers, the " +
          "party line under testing.party retail).";

    /// <summary>
    /// A room chat line, ahead of the town handlers (<see cref="NpcServiceProtocol"/>); false leaves it to them: a request that is not
    /// 056E, 0570, 0571, 0573 or 0574, or of a connection in no room.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("RoomChat.TryProcess", session.ConnectionId);
        if (!On || packet.Length < 2)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (SayRequest or ShoutRequest or TradeRequest or ForceRequest or TellRequest))
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        if (session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        if (!ArenaRoomRegistry.TryFind(session, out var room, out var member))
            return false;
        if (opcode == TellRequest)
            return Tell(session, packet, room, member, repository, out result);
        if (!TryLine(packet, out var text))
        {
            Absorbed(session, opcode, $"({packet.Length} B) is not [seq][text NUL] of at most 0x{LongestRequest:X} bytes");
            return true;
        }
        if (room.Phase == ArenaRoomRegistry.RoomPhase.Launched || member.Phase != ArenaRoomRegistry.MemberPhase.Described)
            return true;
        if (text.IsEmpty)
            return true;
        if (!Admit(session))
        {
            Interlocked.Increment(ref _dropped);
            Absorbed(session, opcode, $"is over {LinesPerWindow} lines per {WindowMilliseconds / 1000} s; dropped");
            return true;
        }
        var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Absorbed(session, opcode, "of a character that is not read; dropped");
            return true;
        }
        var (name, origin) = TownChat.LineOf(character);
        var line = BuildHeard(HeardOf(opcode), name, origin, text);
        var side = SideOnly(opcode);
        var heard = 0;
        // testing.communicationSettings retail: Contact of a member of the other side decides on a shout; the own side always hears.
        var contact = CommunicationSettings.On ? new CommunicationSettings.Speaker(session.CharacterId) : null;
        foreach (var listener in ArenaRoomRegistry.Members(room))
        {
            if (listener.ConnectionId == session.ConnectionId || listener.Phase != ArenaRoomRegistry.MemberPhase.Described)
                continue;
            // A say, trade or force line: only the members of the speaker's team, as each stands at this line.
            if (side && listener.Team != member.Team)
                continue;
            // testing.friends retail: a member with a block either way with the speaker does not hear the line.
            if (Friends.Blocks && FriendsChat.Blocked(repository, new FriendKey(session.AccountId, session.CharacterId), new FriendKey(listener.Account, listener.Character), session.ConnectionId))
                continue;
            if (contact is not null && listener.Team != member.Team && !contact.Reaches(listener.Character))
                continue;
            if (ScenePresence.TryPush(listener.ConnectionId, [line], null))
                heard++;
        }
        if (heard > 0)
            Interlocked.Increment(ref _delivered);
        ConsoleLog.Info($"room chat: Game[{session.ConnectionId}] {KindOf(opcode)} to {heard} member(s) " +
            $"of {(side ? $"team {member.Team}" : "both teams")} of room 0x{room.Id:X8}.");
        return true;
    }

    /// <summary>
    /// 0574 of a member: the same gates as a line (shape, a launched room, a member not described, an empty text, the line limit), then
    /// <see cref="TownChat.RoomTell"/>.
    /// </summary>
    private static bool Tell(GameSessionContext session, ReadOnlySpan<byte> packet, ArenaRoomRegistry.Room room,
        ArenaRoomRegistry.Member member, IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!TryTellLine(packet, out var name, out var text))
        {
            Absorbed(session, TellRequest, $"({packet.Length} B) is not [seq][name NUL][u16 origin][text NUL] of at most " +
                $"0x{LongestTellRequest:X} bytes");
            return true;
        }
        if (room.Phase == ArenaRoomRegistry.RoomPhase.Launched || member.Phase != ArenaRoomRegistry.MemberPhase.Described)
            return true;
        if (text.IsEmpty)
            return true;
        if (!Admit(session))
        {
            Interlocked.Increment(ref _dropped);
            Absorbed(session, TellRequest, $"is over {LinesPerWindow} lines per {WindowMilliseconds / 1000} s; dropped");
            return true;
        }
        result = TownChat.RoomTell(session, name, text, repository, TownChat.OriginOf(packet, name.Length));
        var answer = result.Frames.SelectMany(frame => frame.Packets).FirstOrDefault();
        ConsoleLog.Info($"room chat: Game[{session.ConnectionId}] tell in room 0x{room.Id:X8}: " + (answer is { Length: >= 8 }
            ? $"6A08 kind {BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(6))} back."
            : "nothing back."));
        return true;
    }

    /// <summary>The line the others hear for a request of context 2.</summary>
    private static ushort HeardOf(ushort request) => request switch
    {
        SayRequest => SayHeard,
        ShoutRequest => ShoutHeard,
        TradeRequest => TradeHeard,
        ForceRequest => ForceHeard,
        _ => throw new ArgumentOutOfRangeException(nameof(request)),
    };

    private static string KindOf(ushort request) => request switch
    {
        SayRequest => "say",
        ShoutRequest => "shout",
        TradeRequest => "trade",
        _ => "force",
    };

    /// <summary>
    /// The lines only the speaker's own team hears (<see cref="ArenaRoomRegistry.Member.Team"/>, 0 or 1): the say, the trade line (0571)
    /// and the force line (0573).
    /// </summary>
    internal static bool SideOnly(ushort request) => request is SayRequest or TradeRequest or ForceRequest;

    /// <summary>6A6E (say), 6A70 (shout), 6A71 (trade) or 6A73 (force).</summary>
    public static byte[] BuildHeard(ushort opcode, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        if (opcode is not (SayHeard or ShoutHeard or TradeHeard or ForceHeard))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        if (origin > TownChat.LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "a line's origin is 0 or one the creation screen offers");
        var shown = Field(name, TownChat.NameBytes);
        var said = Utf8Cut(Field(text, int.MaxValue), TownChat.TextBytes);
        if (said.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(text), "a line has a text");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(0);
        writer.WriteUInt16(0);
        writer.WriteBytes(shown);
        writer.WriteByte(0);
        writer.WriteUInt16(origin);
        writer.WriteBytes(said);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>
    /// [op][seq][text][NUL] of <see cref="ShortestRequest"/>..<see cref="LongestRequest"/> bytes with no other NUL: the text.
    /// </summary>
    internal static bool TryLine(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> text)
    {
        text = default;
        if (packet.Length is < ShortestRequest or > LongestRequest || packet[^1] != 0)
            return false;
        var body = packet[6..^1];
        if (body.IndexOf((byte)0) >= 0)
            return false;
        text = body;
        return true;
    }

    internal static bool TryTellLine(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> name, out ReadOnlySpan<byte> text)
    {
        name = text = default;
        if (packet.Length is < ShortestTellRequest or > LongestTellRequest || packet[^1] != 0)
            return false;
        var body = packet[6..];
        var end = body.IndexOf((byte)0);
        if (end is <= 0 or > LongestTellName)
            return false;
        var rest = body[(end + 1)..];
        if (rest.Length < 3)
            return false;
        var line = rest[2..^1];
        if (line.IndexOf((byte)0) >= 0)
            return false;
        name = body[..end];
        text = line;
        return true;
    }

    /// <summary>The bytes up to the first NUL, at most <paramref name="limit"/>.</summary>
    private static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> value, int limit)
    {
        var end = value.IndexOf((byte)0);
        if (end >= 0)
            value = value[..end];
        return value.Length <= limit ? value : value[..limit];
    }

    /// <summary>
    /// At most <paramref name="limit"/> bytes, ending before a UTF-8 continuation byte that would be cut from its sequence.
    /// </summary>
    private static ReadOnlySpan<byte> Utf8Cut(ReadOnlySpan<byte> value, int limit)
    {
        if (value.Length <= limit)
            return value;
        var end = limit;
        var floor = Math.Max(0, limit - LongestContinuation);
        while (end > floor && (value[end] & 0xC0) == 0x80)
            end--;
        return end == 0 || (value[end] & 0xC0) == 0x80 ? value[..limit] : value[..end];
    }

    /// <summary>The continuation bytes of the longest UTF-8 sequence (4 bytes).</summary>
    private const int LongestContinuation = 3;

    /// <summary>One line of the connection against its allowance: <see cref="LinesPerWindow"/> at once, refilled over the window.</summary>
    private static bool Admit(GameSessionContext session)
    {
        var allowance = Allowances.GetValue(session, static _ => new Allowance());
        var now = Clock();
        lock (allowance)
        {
            const long full = (long)LinesPerWindow * WindowMilliseconds;
            if (!allowance.Started)
            {
                allowance.Started = true;
                allowance.Units = full;
            }
            else
            {
                var elapsed = Math.Max(0, now - allowance.Stamp);
                allowance.Units = Math.Min(full, allowance.Units + elapsed * LinesPerWindow);
            }
            allowance.Stamp = now;
            if (allowance.Units < WindowMilliseconds)
                return false;
            allowance.Units -= WindowMilliseconds;
            return true;
        }
    }

    private static void Absorbed(GameSessionContext session, ushort opcode, string why)
    {
        var line = Lines.Admit($"Game[{session.ConnectionId}] room chat 0x{opcode:X4} {why}.");
        if (line is not null)
            ConsoleLog.Warning(line);
    }

    /// <summary>The line allowance of one connection: units of 1 / <see cref="WindowMilliseconds"/> line.</summary>
    private sealed class Allowance
    {
        public bool Started;
        public long Stamp;
        public long Units;
    }
}
