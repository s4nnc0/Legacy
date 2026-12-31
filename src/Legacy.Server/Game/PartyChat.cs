using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class PartyChat
{
    /// <summary>The party line of the town (context 0) and of a room.</summary>
    public const ushort TownRequest = 0x0509, RoomRequest = 0x0572;

    /// <summary>The party line heard outside a room and in a room.</summary>
    public const ushort TownLine = 0x6A09, RoomLine = 0x6A72;

    /// <summary>The lines one connection may send in <see cref="WindowMilliseconds"/>; the rest are dropped.</summary>
    public const int LinesPerWindow = 4;

    /// <summary>The window of <see cref="LinesPerWindow"/>, in milliseconds.</summary>
    public const int WindowMilliseconds = 4000;

    public const int LongestLine = 2 + 2 + 4 + TownChat.NameBytes + 1 + 2 + TownChat.TextBytes + 1;

    /// <summary>The lines of requests dropped: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The clock of the line limit in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private static readonly ConditionalWeakTable<GameSessionContext, Allowance> Allowances = new();

    private static long _delivered;
    private static long _dropped;

    /// <summary>The lines delivered to at least one member since the start.</summary>
    public static long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>The lines over the limit since the start.</summary>
    public static long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>0509 or 0572 of a connection with a character: always taken (true); the line, if any, is pushed to the members.</summary>
    internal static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (!RoomChat.TryLine(packet, out var text))
        {
            Absorbed(session, opcode, $"({packet.Length} B) is not [seq][text NUL] of at most 0x{RoomChat.LongestRequest:X} bytes");
            return true;
        }
        if (text.IsEmpty)
            return true;
        var listeners = PartyRegistry.LinkedOthers(session.ConnectionId, session.CharacterId);
        if (listeners is null)
        {
            // No party: nothing to anyone, one bounded information line.
            if (Lines.Admit($"Game[{session.ConnectionId}] party chat 0x{opcode:X4} of a character in no party; dropped.") is { } line)
                ConsoleLog.Info(line);
            return true;
        }
        if (!Admit(session))
        {
            Interlocked.Increment(ref _dropped);
            Absorbed(session, opcode, $"is over {LinesPerWindow} lines per {WindowMilliseconds / 1000} s; dropped");
            return true;
        }
        if (listeners.Length == 0)
            return true;
        Domain.Character? character;
        try
        {
            character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Absorbed(session, opcode, $"of a character that is not read ({exception.GetType().Name}); dropped");
            return true;
        }
        if (character is null)
        {
            Absorbed(session, opcode, "of a character that is not read; dropped");
            return true;
        }
        var (name, origin) = TownChat.LineOf(character);
        var count = listeners.Length;
        Span<long> connections = stackalloc long[count];
        Span<int> characters = stackalloc int[count];
        Span<int> scenes = stackalloc int[count];
        Span<bool> inRoom = stackalloc bool[count];
        for (var index = 0; index < count; index++)
            (characters[index], connections[index]) = listeners[index];
        ArenaRoomRegistry.HoldMembers(connections, characters, inRoom);
        var speakerInRoom = ArenaRoomRegistry.TryFind(session, out _, out _);
        ScenePresence.PeerInScene(session, 0, out _, out var own);
        var scene = ScenePresence.SceneKeysOf(session.ConnectionId, connections, scenes);
        var body = !speakerInRoom && own is { SceneKey: not 0 } mine && mine.SceneKey == scene ? mine.EntityId : 0;
        var speaker = new FriendKey(session.AccountId, session.CharacterId);
        int heard = 0, skipped = 0;
        for (var index = 0; index < count; index++)
        {
            if (Friends.Blocks && Blocked(session, opcode, repository, speaker, characters[index]))
            {
                skipped++;
                continue;
            }
            var room = inRoom[index];
            var entity = !room && body != 0 && scenes[index] == scene ? body : 0;
            var line = BuildLine(room ? RoomLine : TownLine, entity, name, origin, text);
            if (ScenePresence.TryPush(connections[index], [line], null))
                heard++;
        }
        if (heard > 0)
            Interlocked.Increment(ref _delivered);
        ConsoleLog.Info($"party chat: Game[{session.ConnectionId}] line to {heard} member(s)" +
            (skipped > 0 ? $", {skipped} left out." : "."));
        return true;
    }

    /// <summary>Whether a block stands between the speaker and the listener of this character, in either direction.</summary>
    private static bool Blocked(GameSessionContext session, ushort opcode, IGameRepository repository, FriendKey speaker, int listener)
    {
        try
        {
            return FriendBlocks.IsBlockedEither(repository, speaker, new FriendKey(0, listener));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Absorbed(session, opcode, $"meets a block list that is not read ({exception.GetType().Name}); a member left out");
            return true;
        }
    }

    public static byte[] BuildLine(ushort opcode, int entity, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        if (opcode is not (TownLine or RoomLine))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        if (entity != 0 && entity is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entity), "a line's entity is 0 or a body");
        if (origin > TownChat.LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "a line's origin is 0 or one the creation screen offers");
        var shown = Field(name, TownChat.NameBytes);
        var said = Utf8Cut(Field(text, int.MaxValue), TownChat.TextBytes);
        if (said.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(text), "a line has a text");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteUInt16(0);
        writer.WriteInt32(entity);
        writer.WriteBytes(shown);
        writer.WriteByte(0);
        writer.WriteUInt16(origin);
        writer.WriteBytes(said);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>The bytes up to the first NUL, at most <paramref name="limit"/>.</summary>
    private static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> value, int limit)
    {
        var end = value.IndexOf((byte)0);
        if (end >= 0)
            value = value[..end];
        return value.Length <= limit ? value : value[..limit];
    }

    /// <summary>The continuation bytes of the longest UTF-8 sequence (4 bytes).</summary>
    private const int LongestContinuation = 3;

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

    /// <summary>One line of the connection against its allowance: <see cref="LinesPerWindow"/> at once, refilled over the window.</summary>
    private static bool Admit(GameSessionContext session) => Admit(Allowances, session, Clock());

    internal static bool Admit(ConditionalWeakTable<GameSessionContext, Allowance> allowances, GameSessionContext session, long now)
    {
        var allowance = allowances.GetValue(session, static _ => new Allowance());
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
        var line = Lines.Admit($"Game[{session.ConnectionId}] party chat 0x{opcode:X4} {why}.");
        if (line is not null)
            ConsoleLog.Warning(line);
    }

    /// <summary>The line allowance of one connection: units of 1 / <see cref="WindowMilliseconds"/> line.</summary>
    internal sealed class Allowance
    {
        public bool Started;
        public long Stamp;
        public long Units;
    }
}
