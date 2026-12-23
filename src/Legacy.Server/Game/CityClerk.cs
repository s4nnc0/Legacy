using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Execute Quest of the Clerk's menu.</summary>
public static class CityClerk
{
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 10 || BinaryPrimitives.ReadUInt16BigEndian(packet) != CityNpcMenus.ExecuteQuestRequest ||
            session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0 ||
            !CityNpcMenus.TryGetOpen(session, out var menu) || !ReferenceEquals(menu.World, world) ||
            menu.Account != session.AccountId || menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            !menu.Rows.Contains(CityNpcMenus.ExecuteQuest) ||
            BinaryPrimitives.ReadInt32BigEndian(packet[6..]) != menu.EntityId ||
            !CityNpcRoster.TryFind(session, menu.Scene, menu.EntityId, out var clerk) || clerk.RoleCode != CityNpcRoster.ClerkRole)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        result = GameProtocolResult.One(BuildEmptyQuestList(sequence));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Clerk 0x{clerk.EntityId:X8}: Execute Quest, no quests to take part in.");
        return true;
    }

    public static byte[] BuildEmptyQuestList(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(CityNpcMenus.ExecuteQuestRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        return writer.ToArray();
    }
}
