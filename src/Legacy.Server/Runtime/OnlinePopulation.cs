using System.Collections.Concurrent;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Runtime;

/// <summary>Current process's authenticated human accounts.</summary>
internal static class OnlinePopulation
{
    private static readonly ConcurrentDictionary<long, int> GameAccounts = new();
    private static readonly ConcurrentDictionary<long, int> BattleAccounts = new();

    internal static void GameIdentityChanged(long connection, int account, int character)
    {
        if (account > 0 && character > 0)
            GameAccounts[connection] = account;
        else
            GameClosed(connection);
    }

    internal static void GameClosed(long connection) => GameAccounts.TryRemove(connection, out _);

    internal static void BattleAdmitted(long connection, int account)
    {
        if (account > 0)
            BattleAccounts[connection] = account;
    }

    internal static void BattleClosed(long connection) => BattleAccounts.TryRemove(connection, out _);

    internal static int Count()
    {
        var accounts = new HashSet<int>(GameAccounts.Values);
        accounts.UnionWith(BattleAccounts.Values);
        return accounts.Count;
    }

    internal static byte[]? NoticeFor(GameSessionContext session)
    {
        // The service records authenticated connections before sending the login reply.
        if (!GameAccounts.TryGetValue(session.ConnectionId, out var account) || account != session.AccountId ||
            account <= 0 || session.CharacterId <= 0)
            return null;
        // A separate Battle process holds its own connections: the town adds the characters it sent to a battle that have not come back
        // (the friend list's marks).
        var separate = BattleProcess.Rule == BattleProcessTestingRule.Separate;
        return separate && !Friends.On
            ? GameControl.BuildNotice($"Players currently in town: {Count()}")
            : GameControl.BuildNotice($"Players currently online: {Count() + (separate ? FriendPresence.AwayNow() : 0)}");
    }
}
