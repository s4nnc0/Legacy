using System.Buffers.Binary;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The party block of the room state: S2C 03:01 wire 50 is K, the count of the party with the own entry.</summary>
public static class PartyRoster
{
    /// <summary>Opcode and sequence before the result of 03:01.</summary>
    private const int ResultOffset = 6;

    /// <summary>Wire 50 of 03:01: K, the count of the party with the own entry (<see cref="TownForceTable"/>'s party count).</summary>
    public const int PartyCountOffset = 50;

    /// <summary>The leader's byte when the member itself leads.</summary>
    public const int LeaderIsSelf = 3;

    /// <summary>The most bytes the block adds: the own index, three members of 30-byte names and the leader's byte.</summary>
    public const int MaximumBlockBytes = 2 + 3 * (10 + TownChat.NameBytes);

    /// <summary>The battle launches that empty the client's party.</summary>
    private const ushort LaunchQuest = 0x6C01, LaunchSecond = 0x6C02, LaunchBattle = 0x6C03;

    /// <summary>The party block of one connection's 03:01.</summary>
    internal sealed record Block(IReadOnlyList<PartyWire.Entry> Others, int OwnIndex, int LeaderByte)
    {
        /// <summary>The ids of the others in order.</summary>
        public int[] Ids => [.. Others.Select(entry => entry.Id)];
    }

    /// <summary>The answer with the party block of <paramref name="session"/>'s party; the answer itself when there is none.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, GameProtocolResult response)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        SocialPresence.HookProbe?.Invoke("PartyRoster.Apply", session.ConnectionId);
        GameOutboundFrame[]? frames = null;
        PartyRegistry.Binding? binding = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            var at = IndexOfRoomState(frame.Packets);
            var launch = frame.Packets.Any(Launches);
            if (at < 0 && !launch)
                continue;
            frames ??= [.. response.Frames];
            if (at >= 0)
            {
                binding ??= PartyRegistry.Bind(session.ConnectionId, session.CharacterId);
                var block = binding.Block;
                var patched = block is null ? null : TryInsert(frame.Packets[at], block);
                var held = patched is null ? null : block;
                var before = frame.AfterWrite;
                if (patched is not null)
                {
                    var packets = frame.Packets.ToArray();
                    packets[at] = patched;
                    frame = frame with { Packets = packets };
                }
                frame = frame with
                {
                    AfterWrite = () =>
                    {
                        before?.Invoke();
                        PartyDelivery.RoomStateWritten(session, held);
                    },
                };
            }
            if (launch)
                frame = Watch(session, frame);
            frames[f] = frame;
        }
        if (binding is { Back: > 0 } back)
            Party.Returned(session.ConnectionId, back.Back);
        return frames is null ? response : new GameProtocolResult(frames);
    }

    /// <summary>
    /// The frame, with an after-write step that tells the party's delivery when it holds a battle launch (6C01 / 6C02 / 6C03, which empty
    /// the client's party); the frame itself otherwise.
    /// </summary>
    public static GameOutboundFrame Watch(GameSessionContext session, GameOutboundFrame frame)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(frame);
        if (!frame.Packets.Any(Launches))
            return frame;
        var before = frame.AfterWrite;
        return frame with
        {
            AfterWrite = () =>
            {
                before?.Invoke();
                PartyDelivery.BattleEntered(session);
            },
        };
    }

    /// <summary>Whether the packet is a 03:01 the client's consumer takes, which resets the party array.</summary>
    internal static bool ResetsParty(byte[] packet) =>
        packet.Length >= ResultOffset + 4 &&
        BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.RoomState &&
        BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(ResultOffset)) >= 0;

    /// <summary>Whether the packet is a battle launch that empties the client's party.</summary>
    internal static bool Launches(byte[] packet) =>
        packet.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(packet) is LaunchQuest or LaunchSecond or LaunchBattle;

    /// <summary>
    /// The 03:01 with the block; null (the 03:01 as it is, solo) when <see cref="Insert"/> leaves it or the block is out of the client's
    /// bounds.
    /// </summary>
    private static byte[]? TryInsert(byte[] packet, Block block)
    {
        try
        {
            return Insert(packet, block);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// The 03:01 with <paramref name="block"/> after wire 50 and K set; null when the 03:01 has no K of 0 or 1 at wire 50 (it is then left
    /// as it is).
    /// </summary>
    internal static byte[]? Insert(byte[] packet, Block block)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(block);
        if (!ResetsParty(packet) || packet.Length <= PartyCountOffset || packet[PartyCountOffset] > 1)
            return null;
        var bytes = BuildBlock(block);
        var patched = new byte[packet.Length + bytes.Length];
        packet.AsSpan(0, PartyCountOffset).CopyTo(patched);
        patched[PartyCountOffset] = (byte)(block.Others.Count + 1);
        bytes.CopyTo(patched.AsSpan(PartyCountOffset + 1));
        packet.AsSpan(PartyCountOffset + 1).CopyTo(patched.AsSpan(PartyCountOffset + 1 + bytes.Length));
        return patched;
    }

    /// <summary>The bytes after K: [own index] (K - 1) × {u32 id, u16 origin, u16 0, name, 00, u8 c}.</summary>
    internal static byte[] BuildBlock(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var count = block.Others.Count;
        if (count is < 1 or >= PartyWire.Capacity)
            throw new ArgumentOutOfRangeException(nameof(block), "a party block names one to three other members");
        if (block.OwnIndex < 0 || block.OwnIndex > count)
            throw new ArgumentOutOfRangeException(nameof(block), "the own index is one of the K places");
        if (block.LeaderByte != LeaderIsSelf && (block.LeaderByte < 0 || block.LeaderByte >= count))
            throw new ArgumentOutOfRangeException(nameof(block), "the leader is one of the others or the member itself");
        var writer = new NetworkPacketWriter();
        writer.WriteByte((byte)block.OwnIndex);
        foreach (var entry in block.Others)
        {
            if (entry.Id < SocialId.Base)
                throw new ArgumentOutOfRangeException(nameof(block), "a member is named by its social id");
            if (entry.Origin > TownChat.LastOrigin)
                throw new ArgumentOutOfRangeException(nameof(block), "an origin is 0 or one the creation screen offers");
            if (entry.Name.Length > TownChat.NameBytes || Array.IndexOf(entry.Name, (byte)0) >= 0)
                throw new ArgumentOutOfRangeException(nameof(block), "a name is 30 bytes at most, without a NUL");
            writer.WriteInt32(entry.Id);
            writer.WriteUInt16(entry.Origin);
            writer.WriteUInt16(0);
            writer.WriteBytes(entry.Name);
            writer.WriteByte(0);
            writer.WriteByte(entry.Linked ? (byte)1 : (byte)0);
        }
        writer.WriteByte((byte)block.LeaderByte);
        return writer.ToArray();
    }

    /// <summary>The index of the first 03:01 the consumer takes in the packets, or -1.</summary>
    private static int IndexOfRoomState(IReadOnlyList<byte[]> packets)
    {
        for (var p = 0; p < packets.Count; p++)
            if (ResetsParty(packets[p]))
                return p;
        return -1;
    }
}
