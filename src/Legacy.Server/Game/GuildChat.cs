using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The guild line.</summary>
internal static class GuildChat
{
    public const ushort TownRequest = 0x0551, RoomRequest = 0x057F;

    /// <summary>The lines of requests dropped: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    private static readonly ConditionalWeakTable<GameSessionContext, PartyChat.Allowance> Allowances = new();

    /// <summary>The requests of the guild command, in every context that sends one.</summary>
    public static bool Takes(ushort opcode) =>
        opcode is TownRequest or RoomRequest or 0x0593 or 0x05A7 or 0x05BB or 0x05CF or 0x05E3 or 0x05F7;

    public static void Say(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (TownRequest or RoomRequest) || !RoomChat.TryLine(packet, out var text))
        {
            Drop(session, opcode, $"({packet.Length} B) is no line of a town or a room");
            return;
        }
        if (text.IsEmpty)
            return;
        // Counted before the guild is looked for, so no line of any kind asks the storage more often than this.
        if (!PartyChat.Admit(Allowances, session, GuildRegistry.Clock()))
        {
            Drop(session, opcode, $"is over {PartyChat.LinesPerWindow} lines in {PartyChat.WindowMilliseconds / 1000} s");
            return;
        }
        GuildDirectory.Seat? seat;
        try
        {
            seat = GuildDirectory.Of(repository, session.CharacterId);
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            Drop(session, opcode, $"while the guilds are not read ({exception.GetType().Name})");
            return;
        }
        if (seat is null)
        {
            Drop(session, opcode, "of a character without a guild");
            return;
        }
        var (told, blocked) = Relay(session, opcode, text, seat, repository);
        Guild.Note($"guild chat: Game[{session.ConnectionId}] line to {told} member(s){(blocked > 0 ? $", {blocked} left out" : "")}.");
    }

    private static (int Told, int Blocked) Relay(GameSessionContext session, ushort opcode, ReadOnlySpan<byte> text, GuildDirectory.Seat seat,
        IGameRepository repository)
    {
        var others = seat.Guild.Members.Select(member => member.CharacterId).Where(id => id != session.CharacterId).ToHashSet();
        var scenes = ScenePresence.ScenesOfCharacters(others);
        var listeners = ScenePresence.ConnectionsOfCharacters(others)
            .Where(item => scenes.TryGetValue(item.Key, out var scene) && scene != FriendPresence.ResultsSceneKey).ToArray();
        if (listeners.Length == 0)
            return (0, 0);
        var characters = listeners.Select(item => item.Key).ToArray();
        var connections = listeners.Select(item => item.Value).ToArray();
        var bodies = new int[listeners.Length];
        var inRoom = new bool[listeners.Length];
        ArenaRoomRegistry.HoldMembers(connections, characters, inRoom);
        ScenePresence.PeerInScene(session, 0, out _, out var own);
        var here = ScenePresence.SceneKeysOf(session.ConnectionId, connections, bodies);
        var body = own is { SceneKey: not 0 } mine && mine.SceneKey == here && !ArenaRoomRegistry.TryFind(session, out _, out _) ? mine.EntityId : 0;
        var (name, origin) = GuildWire.LineOf(seat.Member);
        var (told, blocked) = (0, 0);
        for (var index = 0; index < listeners.Length; index++)
        {
            if (Friends.Blocks && Blocked(session, opcode, characters[index], repository))
            {
                blocked++;
                continue;
            }
            var shown = !inRoom[index] && bodies[index] == here ? body : 0;
            if (ScenePresence.TryPush(connections[index], [GuildWire.BuildLine(inRoom[index], shown, name, origin, text)], null))
                told++;
        }
        return (told, blocked);
    }

    private static bool Blocked(GameSessionContext session, ushort opcode, int listener, IGameRepository repository)
    {
        try
        {
            return FriendBlocks.IsBlockedEither(repository, new FriendKey(session.AccountId, session.CharacterId), new FriendKey(0, listener));
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            Drop(session, opcode, $"meets a block list that is not read ({exception.GetType().Name}); a member left out");
            return true;
        }
    }

    private static void Drop(GameSessionContext session, ushort opcode, string why)
    {
        if (Lines.Admit($"guild chat: Game[{session.ConnectionId}] 0x{opcode:X4} {why}; dropped.") is { } line)
            ConsoleLog.Info(line);
    }
}
