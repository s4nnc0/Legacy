using System.Net.Sockets;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>Every open Game connection's socket and cancellation, by its id, under battleProcess: separate.</summary>
public static class GameSources
{
    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }

    /// <summary>Right after the Game connection is registered; dispose when the connection ends.</summary>
    public static IDisposable Track(GameSessionContext session, Socket socket, CancellationTokenSource connection)
    {
        if (GameSplit.Current is not { } split)
            return Nothing.Instance;
        return split.Track(session, socket, connection);
    }
}
