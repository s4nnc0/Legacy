using System.Buffers.Binary;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>What the Game read loop does after each processed packet, outside the connection's send gate.</summary>
public static class PacketHooks
{
    private static ClickMenuTestingRule _clickMenus = ClickMenuTestingRule.Sticky;

    public static ClickMenuTestingRule ClickMenus => _clickMenus;

    public static void UseClickMenus(ClickMenuTestingRule rule) => _clickMenus = rule;

    public static void After(GameConnectionRegistry connections, GameSessionContext session, int characterBefore, ReadOnlySpan<byte> packet)
    {
        DuplicateLogins.AfterPacket(connections, session, characterBefore);
        // 68:19 comes when the client has control again: the Desk/Wardrobe/Armory/Bookshelf menu and its panel are closed.
        if (_clickMenus == ClickMenuTestingRule.CloseOnReady && packet.Length >= 2 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneControlReady && session.ClickMenuOpen)
            session.ClickMenuOpen = false;
        // testing.battleTell: the tells kept while the character was in a battle follow its scene entry (BattleTell); off: nothing.
        if (BattleTell.On) BattleTell.After(session, packet);
    }
}
