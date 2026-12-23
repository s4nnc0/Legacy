using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static class DuplicateLogins
{
    private static DuplicateLoginTestingRule _rule = DuplicateLoginTestingRule.Allow;

    public static DuplicateLoginTestingRule Rule => _rule;

    public static void Use(DuplicateLoginTestingRule rule) => _rule = rule;

    /// <summary>Whether two connections hold one character, so that neither is shown the other's body nor hears its lines.</summary>
    internal static bool HidesTwin(int account, int character, int otherAccount, int otherCharacter) =>
        _rule == DuplicateLoginTestingRule.ReplaceOld && character > 0 && character == otherCharacter && account == otherAccount;

    /// <summary>Called by the Game read loop after a packet was processed; the character before the packet tells a new login.</summary>
    public static void AfterPacket(GameConnectionRegistry connections, GameSessionContext session, int characterBefore)
    {
        if (_rule != DuplicateLoginTestingRule.ReplaceOld || session.CharacterId <= 0 || session.CharacterId == characterBefore)
            return;
        var closed = connections.RetireOtherConnectionsOf(session);
        if (closed > 0)
            ConsoleLog.Info($"Game[{session.ConnectionId}] character {session.CharacterId} logged in again: {closed} older Game connection(s) closed.");
    }
}
