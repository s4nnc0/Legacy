using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>S2C 6827, a body's rank and title: opcode, u32 entity, u8 Status, u8 title (6 bytes of payload, no sequence).</summary>
public static class StatusPush
{
    public const ushort Opcode = 0x6827;

    /// <summary>The payload the parser needs: u32 entity, u8 Status, u8 title.</summary>
    public const int PayloadLength = 6;

    /// <summary>S2C 6827 for <paramref name="entityId"/>: 8 bytes; the Status 0..20 and the title as the client reads them.</summary>
    public static byte[] Build(int entityId, byte status, byte title)
    {
        if (status > CharacterProgress.MaximumStatus)
            throw new ArgumentOutOfRangeException(nameof(status), $"The Status is 0..{CharacterProgress.MaximumStatus} (24:130 + Status).");
        var packet = new byte[2 + PayloadLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, Opcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), entityId);
        packet[6] = status;
        packet[7] = ProgressSnapshot.ShownTitle(status, title);
        return packet;
    }

    public static byte[] Promoted(GameSessionContext session, byte status, byte title)
    {
        ArgumentNullException.ThrowIfNull(session);
        var own = Build(GameWireCodec.PlayerEntityId, status, title);
        var peers = ScenePresence.Relay(session.ConnectionId, owner =>
                owner.EntityId is >= ScenePresence.FirstEntityId and <= ScenePresence.LastEntityId
                    ? [Build(owner.EntityId, status, title)]
                    : [],
            $"6827 Status {status} of character {session.CharacterId}");
        ConsoleLog.Info($"Game[{session.ConnectionId}] Status {status} (24:{130 + status}): the own 6827 (entity 0x{GameWireCodec.PlayerEntityId:X}) " +
            $"and {peers} peer(s) of the scene.");
        return own;
    }
}
