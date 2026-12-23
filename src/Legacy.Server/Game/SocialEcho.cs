using System.Buffers.Binary;

namespace Legacy.Server.Game;

/// <summary>
/// testing.party / testing.friends / testing.guild retail: the answer to C2S 68:19 of a connection that is asked to join a party or a guild
/// or to befriend.
/// </summary>
internal static class SocialEcho
{
    private static readonly byte[] Bare = GameWireCodec.BuildSceneControlReady();
    private static long _held;

    /// <summary>The answers left out since the start.</summary>
    internal static long Held => Interlocked.Read(ref _held);

    public static bool Holds(GameSessionContext session, ReadOnlySpan<byte> packet, GameProtocolResult response)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        if (packet.Length != 2 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.SceneControlReady || !IsBare(response))
            return false;
        var connection = session.ConnectionId;
        if (!((Party.On && PartyRegistry.IsAsked(connection)) || (Friends.On && FriendRequests.IsAsked(connection)) ||
              (Guild.On && GuildRegistry.IsAsked(connection))))
            return false;
        Interlocked.Increment(ref _held);
        return true;
    }

    private static bool IsBare(GameProtocolResult response) =>
        response.Frames.Count == 1 && response.Frames[0] is { Delay.Ticks: 0, CanSend: null, AfterWrite: null, Cancellation.CanBeCanceled: false, Packets.Count: 1 } frame &&
        frame.Packets[0].AsSpan().SequenceEqual(Bare);
}
