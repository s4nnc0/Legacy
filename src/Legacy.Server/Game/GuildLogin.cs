using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// The guild block of a Game connection: 7105 once, behind the answer of its first GameSync into a town scene or a House.
/// </summary>
internal static class GuildLogin
{
    private sealed record Told(int CharacterId);

    private static readonly ConditionalWeakTable<GameSessionContext, Told> Sent = new();

    /// <summary>The answer with the block behind it when it is this connection's first town entry; the answer itself otherwise.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> packet, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        SocialPresence.HookProbe?.Invoke("GuildLogin.Apply", session.ConnectionId);
        if (!Guild.On || packet.Length != 10 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.GameSync ||
            session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0 ||
            Sent.TryGetValue(session, out var told) && told.CharacterId == session.CharacterId ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind is not (SceneKind.Generic or SceneKind.House))
            return response;
        GuildDirectory.Seat? seat;
        try
        {
            seat = GuildDirectory.Of(repository, session.CharacterId);
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            // Not marked as told: the next scene asks again.
            Guild.Fault($"guild: Game[{session.ConnectionId}] the guilds are not read ({exception.GetType().Name}); no 7105.");
            return response;
        }
        Sent.AddOrUpdate(session, new Told(session.CharacterId));
        // The stall check of the frames' FIFOs runs on the party registry's timer.
        PartyRegistry.EnsureTimer();
        if (seat is not null)
            Guild.LoggedIn(session, seat);
        return new GameProtocolResult([.. response.Frames, Frame(session, [], BlockOf(seat), seat)]);
    }

    /// <summary>A frame that ends with the client's block (7105, 7106 or 0C01).</summary>
    public static GameOutboundFrame Frame(GameSessionContext session, byte[][] before, byte[] block, GuildDirectory.Seat? told) =>
        new([.. before, block], TimeSpan.Zero)
        {
            AfterWrite = () =>
            {
                var now = GuildDirectory.Cached(session.CharacterId);
                if (now?.Guild.Id != told?.Guild.Id || now?.Member.Rank != told?.Member.Rank)
                    PartyDelivery.Enqueue(session.ConnectionId, BlockOf(now));
            },
        };

    /// <summary>7105 for a place in a guild, or the empty one.</summary>
    public static byte[] BlockOf(GuildDirectory.Seat? seat) => seat is null
        ? GuildWire.BuildBlock(0, 0, "")
        : GuildWire.BuildBlock(seat.Guild.Id, seat.Member.Rank, seat.Guild.Name);
}
